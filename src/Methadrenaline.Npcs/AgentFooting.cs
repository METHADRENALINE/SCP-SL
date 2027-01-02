using System.Collections.Generic;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps.Scp106;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private float nextSupportCheck;
    private float FootOffset { get; set; } = .9f;
    private Vector3 reportedScale = Vector3.one;
    private float scaleReadyAt;
    private HashSet<uint>? scaleViewers;

    internal void RefreshScale(float now)
    {
        if (Player.RoleBase is not IFpcRole role || !role.FpcModule.ModuleReady) return;
        var scale = Player.Scale;
        if (scale != reportedScale)
        {
            reportedScale = scale;
            scaleViewers?.Clear();
            scaleReadyAt = now + .4f;
        }
        if (now < scaleReadyAt || scale == Vector3.one && scaleReadyAt == 0) return;
        FootOffset = new BodySize(role.FpcModule.CharController).Offset;
        var hub = Player.ReferenceHub;
        var viewers = hub.netIdentity.observers;
        if (viewers == null) return;
        foreach (var connection in viewers.Values)
        {
            if (connection is ActorConnection || !connection.isReady || !connection.identity) continue;
            var id = connection.identity.netId;
            if (scale != Vector3.one)
            {
                var distance = (connection.identity.transform.position - Player.Position).sqrMagnitude;
                if (distance > 900f) scaleViewers?.Remove(id);
                if (distance > 400f || !(scaleViewers ??= new()).Add(id)) continue;
            }
            connection.Send(new SyncedScaleMessages.ScaleMessage(scale, hub));
        }
        scaleReadyAt = 0;
    }

    private readonly struct BodySize
    {
        internal readonly float Radius, Height, Step, Skin, Offset;

        internal BodySize(CharacterController body)
        {
            var scale = body.transform.lossyScale;
            Radius = body.radius * Mathf.Max(scale.x, scale.z);
            Height = Mathf.Max(Radius * 2f, body.height * scale.y);
            Offset = JumpArc.FootOffset(Height, Radius, body.center.y * scale.y);
            Step = body.stepOffset;
            Skin = body.skinWidth;
        }

        internal bool Fits(Vector3 floor) =>
            !Physics.CheckCapsule(floor + Vector3.up * (Radius + .04f),
                floor + Vector3.up * (Height - Radius + .04f), Radius - .01f,
                FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore);
    }

    internal void CheckFooting(FirstPersonMovementModule module, ref Vector3 move)
    {
        float now = Time.realtimeSinceStartup;
        if (now < nextSupportCheck || move.y >= 0 || !module.IsGrounded || ridingLift || approachLocked ||
            openThreshold != null || PursuitJumpActive || module.Noclip.IsActive) return;
        nextSupportCheck = now + .23f;
        var body = module.CharController;
        if (!body || !body.enabled) return;
        var size = new BodySize(body);
        FootOffset = size.Offset;
        if (Player.RoleBase is Scp106Role oldMan && (oldMan.Sinkhole.IsDuringAnimation ||
            oldMan.Sinkhole.SubmergeProgress > 0f)) return;
        Vector3 center = body.transform.TransformPoint(body.center);
        float half = size.Height * .5f;
        if (!Physics.Raycast(center, Vector3.down, out var support, half, FpcStateProcessor.Mask,
            QueryTriggerInteraction.Ignore) || support.normal.y < .95f) return;
        float depth = half - support.distance;
        if (!JumpArc.Embedded(depth, size.Skin, half) || !size.Fits(support.point)) return;
        for (int i = 0; i < 4; i++)
        {
            var axis = i < 2 ? Vector3.right : Vector3.forward;
            var point = center + axis * (size.Radius * (i % 2 == 0 ? .8f : -.8f));
            if (!Physics.Raycast(point, Vector3.down, out var hit, half, FpcStateProcessor.Mask,
                QueryTriggerInteraction.Ignore) || hit.normal.y < .95f ||
                Mathf.Abs(hit.distance - support.distance) > .035f) return;
        }
        move.y = Mathf.Min(depth, .095f);
        nextSupportCheck = now + .04f;
        Journal?.Emit("npc.footing", new { depth, size.Height }, support.point);
    }
}

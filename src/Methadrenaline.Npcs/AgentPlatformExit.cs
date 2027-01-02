using MapGeneration;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps.Scp096;
using PlayerRoles.PlayableScps.Scp106;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private bool liningUpExit;
    private float idleOnDeck, retryExit;
    private float? alternateLane;

    private bool OnPlatformOrRail()
    {
        if (area?.Room.Name != RoomName.Hcz106) return false;
        var local = area.Room.transform.InverseTransformPoint(Player.Position - Vector3.up * FootOffset);
        return PlatformExit.OnDeck(local.x, local.y, local.z) || PlatformExit.OnRail(local.x, local.y, local.z);
    }

    private bool LeavingDeckPath()
    {
        int next = pathNode + pathDirection;
        if (next < 0 || next >= PlatformPath.Spine.Length) return true;
        var node = PlatformPath.Spine[next];
        return !PlatformExit.AboveDeck(node.x, node.z);
    }

    private bool TryPlatformExit(float now)
    {
        if (area?.Room.Name != RoomName.Hcz106 || Motor?.JumpController == null || ObservedStatue ||
            ridingLift || approachLocked || Player.RoleBase is Scp106Role man && man.Sinkhole.SubmergeProgress > 0)
            return false;

        var module = Motor.MainModule;
        if (!module.IsGrounded || module.Noclip.IsActive) return false;
        var frame = area.Room.transform;
        var size = new BodySize(module.CharController);
        FootOffset = size.Offset;
        var local = frame.InverseTransformPoint(module.Position - Vector3.up * size.Offset);
        bool rail = PlatformExit.OnRail(local.x, local.y, local.z);
        if (!rail && !PlatformExit.OnDeck(local.x, local.y, local.z))
        {
            idleOnDeck = retryExit = 0;
            alternateLane = null;
            return false;
        }

        var destination = Goal;
        if (!destination.HasValue && Player.IsSCP && Intent is Intent.Ambush or Intent.Fight &&
            visibleEnemy is { IsAlive: true } enemy && CanSeeTarget(enemy)) destination = enemy.Position;
        if (destination is { } point)
        {
            idleOnDeck = 0;
            var target = frame.InverseTransformPoint(point);
            if (PlatformExit.AboveDeck(target.x, target.z) && target.y >= PlatformExit.Deck - .15f &&
                (!rail || CanReachPlatform())) return false;
        }
        else if (!rail)
        {
            if (Intent is Intent.Fight or Intent.Support or Intent.Loot or Intent.Hide) return false;
            if (idleOnDeck == 0) idleOnDeck = now + profile.Range(1.2f, 2.4f);
            if (now < idleOnDeck) return false;
        }

        if (learnedPath == PlatformPath && !LeavingDeckPath() && visibleEnemy == null && Goal is { } goal &&
            (learnedDestination - (passage?.Entrance ?? goal)).sqrMagnitude <= 9f)
            return false;

        if (trail != null) EndTrail(now, "platform");
        learnedPath = airbornePath = null;
        nextLearnedPath = now + 2.5f;
        vaultUntil = ledgeUntil = 0;
        if (rail)
        {
            var probe = frame.TransformPoint(new Vector3(local.x, 0, PlatformExit.Landing));
            if (!FindTop(probe, probe.y, out var floor) || Mathf.Abs(floor.y - probe.y) > .15f ||
                !size.Fits(floor)) return false;
            leap = new Leap { Started = now, Landing = floor, Descending = true };
            steeringGoal = floor;
            walking = true;
            return true;
        }
        if (local.z < -5.3f)
        {
            bool left = local.x < (PlatformExit.Left + PlatformExit.Right) * .5f;
            float lane = (left ? -.95f : 12f) + profile.Bias * .25f;
            float z = local.z < -15f && local.x is > .1f and < 11.3f ? -16.7f : -4.4f;
            WalkToward(frame.TransformPoint(new Vector3(lane, local.y + size.Offset, z)), now);
            return true;
        }

        liningUpExit = walking = true;
        steeringGoal = frame.TransformPoint(new Vector3(alternateLane ?? local.x, 0, PlatformExit.Landing));
        stuckSince = waypointProgressAt = 0;
        return true;
    }

    private Vector3 SteerPlatformExit(FirstPersonMovementModule module, float now)
    {
        if (area?.Room.Name != RoomName.Hcz106 || silentSpot.HasValue || ObservedStatue || module.Motor.InputLocked ||
            module.Motor.MovementLocked || module.Motor.JumpController == null ||
            Player.RoleBase is Scp096Role shy && shy.StateController.AbilityState != Scp096AbilityState.None)
            return Vector3.zero;

        RageApproach = 1f;
        var frame = area.Room.transform;
        var size = new BodySize(module.CharController);
        var feet = module.Position - Vector3.up * size.Offset;
        var local = frame.InverseTransformPoint(feet);
        if (!module.IsGrounded) return frame.forward;
        if (!PlatformExit.OnDeck(local.x, local.y, local.z))
        {
            liningUpExit = walking = false;
            NextDecision = now;
            return Vector3.zero;
        }
        float x = Mathf.Clamp(alternateLane ?? local.x, PlatformExit.Left + .7f, PlatformExit.Right - .7f);
        if (Mathf.Abs(x - local.x) > Mathf.Max(.12f, module.MaxMovementSpeed * Time.fixedDeltaTime * .55f))
            return frame.right * Mathf.Sign(x - local.x);
        alternateLane = null;
        if (local.z < PlatformExit.Takeoff) return frame.forward;
        if (now < retryExit || now < nextJump || module.StateProcessor.CrouchPercent > .02f) return Vector3.zero;

        float limit = module.MaxMovementSpeed;
        if (Player.Role == RoleTypeId.Scp096 && !CanSwing096()) limit = Mathf.Min(limit, 3.9f);
        var arc = CurrentArc(module, size, limit);
        if (ClearLane(local.x, out var landing))
        {
            liningUpExit = false;
            idleOnDeck = 0;
            BeginLeap(module, landing, null, now, descending: true);
            return frame.forward;
        }
        if (local.z < PlatformExit.Front - .005f) return frame.forward;
        retryExit = now + .45f;
        for (int i = 1; i <= 4; i++)
        {
            float lane = local.x + (i % 2 == 0 ? -1 : 1) * ((i + 1) / 2) * 1.3f;
            if (lane < PlatformExit.Left + .7f || lane > PlatformExit.Right - .7f ||
                !ClearLane(lane, out _) || !CanWalkDirect(module.Position,
                    module.Position + frame.right * (lane - local.x), false, null)) continue;
            alternateLane = lane;
            break;
        }
        return Vector3.zero;

        bool ClearLane(float lane, out Vector3 floor)
        {
            var railProbe = frame.TransformPoint(new Vector3(lane, 0, PlatformExit.Rail));
            var probe = frame.TransformPoint(new Vector3(lane, 0, PlatformExit.Landing));
            return FindTop(probe, probe.y, out floor) && FindTop(railProbe, railProbe.y, out var rail) &&
                PlatformExit.CanLand(arc, local.z, local.y, rail.y - railProbe.y, floor.y - probe.y,
                    size.Radius, size.Skin, Time.fixedDeltaTime, out var flight) &&
                ClearJumpPath(feet + frame.right * (lane - local.x), floor, size, arc, flight);
        }
    }

    internal void GuardPlatformEdge(FirstPersonMovementModule module, ref Vector3 move)
    {
        if (area?.Room.Name != RoomName.Hcz106 || move.y > 0f || !module.IsGrounded) return;
        var frame = area.Room.transform;
        var local = frame.InverseTransformPoint(module.Position - Vector3.up * FootOffset);
        if (!PlatformExit.OnDeck(local.x, local.y, local.z)) return;
        var step = frame.InverseTransformVector(move);
        step.x = PlatformExit.LimitStep(local.x, step.x, PlatformExit.Left, PlatformExit.Right);
        step.z = PlatformExit.LimitStep(local.z, step.z, PlatformExit.Back, PlatformExit.Front);
        move = frame.TransformVector(step);
    }
}

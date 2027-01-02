using Interactables.Interobjects.DoorUtils;
using MapGeneration;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps.Scp096;
using PlayerRoles.PlayableScps.Scp106;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private struct Leap
    {
        internal Vector3 Landing;
        internal Vector3? Beyond;
        internal float Started;
        internal bool Airborne, Descending;
    }

    private Leap leap;
    private float nextJumpProbe, avoidLandingUntil;
    private Vector3 missedLanding;
    private bool PursuitJumpActive => leap.Started > 0;
    private static readonly DemonstratedPath PlatformPath = System.Array.Find(DemonstratedPath.All,
        path => path.Room == RoomName.Hcz106 && path.JumpFrom >= 0 && path.ReverseJumpFrom >= 0);

    private bool PursuingPoint(Vector3 target, float now) =>
        Intent == Intent.Fight && visibleEnemy != null && target == visibleEnemy.Position ||
        Intent == Intent.Search && target == memory && (TrackingPrey(now) || CanSwing096());

    private bool CanReachPlatform()
    {
        if (Player.Role == RoleTypeId.Scp173) return true;
        if (Motor?.JumpController == null || Player.Role == RoleTypeId.Scp096 && !CanSwing096()) return false;
        var module = Motor.MainModule;
        return CurrentArc(module, new BodySize(module.CharController)).CanUsePlatformRoute();
    }

    private Vector3? PlatformApproach(Vector3 target, Vector3 feet, float now, ref Vector3 direction)
    {
        var frame = area!.Room.transform;
        var position = frame.InverseTransformPoint(feet);
        if (position.y > .45f || !FacilityMap.Floor(target, out var support) ||
            Mathf.Abs(frame.InverseTransformPoint(support).y - 1.45f) > .2f) return null;
        float skipX = avoidLandingUntil > now ? frame.InverseTransformPoint(missedLanding).x : float.PositiveInfinity;
        if (position.x is > -2.05f and < 13.4f && position.z is > -1.42f and < 1.65f &&
            Mathf.Abs(skipX - position.x) > .85f)
        {
            direction = -frame.forward;
            return null;
        }

        var path = PlatformPath.Spine;
        var left = path[PlatformPath.ReverseJumpFrom - 1];
        var right = path[PlatformPath.JumpFrom + 1];
        float x = Mathf.Abs(left.x - position.x) < Mathf.Abs(right.x - position.x) ? left.x : right.x;
        var start = path[PlatformPath.JumpFrom];
        start.x = x + .24f * profile.Bias;
        if (Mathf.Abs(skipX - start.x) < 1f)
            start.x += x == left.x ? 1.3f : -1.3f;
        return frame.TransformPoint(start);
    }

    private bool TryPursuitJump(Vector3 target, float now)
    {
        if (now < nextJump || Motor?.JumpController == null ||
            !Motor.MainModule.IsGrounded || Motor.InputLocked || Motor.MovementLocked ||
            Player.IsDisarmed || stealth || crossing || ridingLift || approachLocked || openThreshold != null ||
            airbornePath != null || trailJump > 0 || area == null || area.Tesla != null ||
            Player.Role is RoleTypeId.Scp173 || Player.RoleBase is Scp106Role man && man.Sinkhole.SubmergeProgress > 0 ||
            Player.RoleBase is Scp096Role shy && (!CanSwing096() || shy.StateController.AbilityState != Scp096AbilityState.None))
            return false;
        bool pursuing = PursuingPoint(target, now);
        if (!pursuing && (!WalkingToLedge() || !jumpsRailings)) return false;
        Vector3 flat = Flat(target - Player.Position);
        bool platform = area.Room.Name == RoomName.Hcz106 && pursuing;
        if (flat.sqrMagnitude < .2f || !platform && (now < nextJumpProbe || flat.sqrMagnitude > 196f) ||
            Service.Map.At(target) != area ||
            area.CheckpointArmory != null && AcrossArmoryWall(target, now)) return false;
        var module = Motor.MainModule;
        var body = new BodySize(module.CharController);
        var feet = module.Position - Vector3.up * body.Offset;
        var direction = flat.normalized;
        var fallback = platform && target.y > feet.y + 1.35f ? PlatformApproach(target, feet, now, ref direction) : null;
        if (now >= nextJumpProbe)
        {
            nextJumpProbe = now + (pursuing ? .13f : .45f);
            if (TryJumpAhead(module, body, feet, direction, target, now, fallback == null)) return true;
        }
        if (fallback is not { } approach || RecentlyFailed(approach, now)) return false;
        WalkToward(approach, now);
        return true;

        bool WalkingToLedge() => Intent is Intent.Search or Intent.Follow or Intent.Explore or Intent.Patrol &&
            target.y > Player.Position.y + .32f && !MoveQuietly(now);
    }

    private bool TryJumpAhead(FirstPersonMovementModule module, BodySize body, Vector3 feet,
        Vector3 direction, Vector3 target, float now, bool allowRunUp)
    {
        if (area == null) return false;
        if (!Physics.Raycast(feet + Vector3.up * (body.Step + .14f), direction, out var obstacle,
                Mathf.Min(Flat(target - feet).magnitude, 3.4f), FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) ||
            obstacle.normal.y > .45f || obstacle.collider.GetComponentInParent<DoorVariant>() != null ||
            obstacle.collider.GetComponentInParent<BreakableWindow>() != null) return false;

        var inward = -Flat(obstacle.normal).normalized;
        if (Vector3.Dot(inward, direction) < .5f) return false;
        Vector3 edge = obstacle.point + inward * .035f;
        if (!FindTop(edge, feet.y, out var top) || top.y - feet.y <= body.Step + .07f ||
            !body.Fits(top) || InOpenShaft(area, top)) return false;

        var arc = CurrentArc(module, body);
        if (top.y - feet.y > arc.Apex + body.Step + .12f) return false;
        bool ledge = FindTop(top + inward * (body.Radius + .09f), top.y, out var surface) &&
            Mathf.Abs(surface.y - top.y) < .15f && body.Fits(surface);
        Vector3? beyond = null;
        if (!ledge)
        {
            for (float reach = .55f; reach <= 3.8f; reach += .22f)
            {
                if (!FindTop(top + inward * reach, feet.y, out var lip) || lip.y < feet.y - .35f) continue;
                for (int i = 0; i < 2; i++)
                {
                    if (!FindTop(lip - inward * .1f, lip.y, out var closer) || Mathf.Abs(closer.y - lip.y) > .08f) break;
                    lip = closer;
                }
                if (!FindTop(lip + inward * .14f, lip.y, out surface) || Mathf.Abs(surface.y - lip.y) > .14f ||
                    !body.Fits(surface) || InOpenShaft(area, surface)) continue;
                beyond = surface;
                break;
            }
            if (!beyond.HasValue) return false;
        }

        float run = Flat(top - feet).magnitude;
        var landing = beyond ?? surface;
        if (Vector3.Dot(Flat(target - landing), inward) < -.65f ||
            now < avoidLandingUntil && (Flat(missedLanding - landing).sqrMagnitude < .64f ||
                Flat(missedLanding - top).sqrMagnitude < .64f)) return false;
        if (run > 1.85f || !ledge && run > .74f && arc.Apex < landing.y - feet.y)
        {
            if (!allowRunUp || area.Room.Name != RoomName.Hcz106 && run > 1.85f) return false;
            var near = top - direction * .48f;
            near.y = feet.y + body.Offset;
            if (!CanWalkDirect(module.Position, near, false, null)) return false;
            steeringGoal = near;
            walking = true;
            nextJumpProbe = 0;
            return true;
        }

        if (SafeArc(feet, landing, body, arc) &&
            (ledge || arc.Apex >= landing.y - feet.y && top.y - feet.y < arc.Apex))
            return BeginLeap(module, landing, null, now);

        if (beyond.HasValue && SafeArc(feet, top, body, arc) &&
            SafeArc(top, landing, body, arc))
            return BeginLeap(module, top, landing, now);
        return false;
    }

    private static JumpArc CurrentArc(FirstPersonMovementModule module, BodySize size, float speedLimit = float.PositiveInfinity)
    {
        float speed = module.SprintSpeed > 0f
            ? module.VelocityForState(PlayerMovementState.Sprinting, true) : module.MaxMovementSpeed;
        return new JumpArc(Mathf.Min(speed, speedLimit), module.JumpSpeed * module.Motor.JumpController.JumpMultiplier,
            -module.Motor.GravityController.Gravity.y, size.Step);
    }

    private static bool FindTop(Vector3 point, float baseY, out Vector3 floor)
    {
        point.y = baseY + 2.45f;
        if (Physics.Raycast(point, Vector3.down, out var hit, 3.25f, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) &&
            hit.normal.y >= .8f && hit.collider.GetComponentInParent<DoorVariant>() == null &&
            hit.collider.GetComponentInParent<BreakableWindow>() == null)
        {
            floor = hit.point;
            return true;
        }
        floor = default;
        return false;
    }

    private bool SafeArc(Vector3 from, Vector3 to, BodySize size, JumpArc arc) =>
        arc.Reach(to.y - from.y, Flat(to - from).magnitude, out float flight) &&
        ClearJumpPath(from, to, size, arc, flight);

    private bool ClearJumpPath(Vector3 from, Vector3 to, BodySize size, JumpArc arc, float flight)
    {
        var offset = Flat(to - from);
        if (area == null || InOpenShaft(area, to) || !size.Fits(to)) return false;
        var head = Vector3.up * (size.Height - size.Radius);
        Vector3 previous = from;
        for (int i = 1; i <= 6; i++)
        {
            float t = i / 6f;
            var point = from + Vector3.ClampMagnitude(offset, arc.Travel(flight * t)) + Vector3.up * arc.Height(flight * t);
            if (InOpenShaft(area, point)) return false;
            var delta = point - previous;
            if (Physics.CapsuleCast(previous + Vector3.up * (size.Radius + size.Step + size.Skin),
                previous + head, size.Radius - .025f, delta.normalized, out var hit, delta.magnitude,
                FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) &&
                (to.y < from.y - .65f || hit.normal.y < -.1f || hit.collider.GetComponentInParent<DoorVariant>() != null ||
                 hit.collider.GetComponentInParent<BreakableWindow>() != null ||
                 !FindTop(hit.point + offset.normalized * .035f, from.y, out var rim) ||
                 rim.y > from.y + arc.Apex + size.Step || !size.Fits(rim))) return false;
            previous = point;
        }
        return true;
    }

    private bool BeginLeap(FirstPersonMovementModule module, Vector3 landing, Vector3? beyond, float now, bool descending = false)
    {
        leap = new Leap { Started = now, Landing = landing, Beyond = beyond, Descending = descending };
        steeringGoal = landing;
        walking = true;
        Input = Flat(landing - module.Position).normalized;
        module.CurrentMovementState = PlayerMovementState.Sprinting;
        RageApproach = 1f;
        spacing = Vector3.zero;
        stuckSince = waypointProgressAt = 0;
        module.Motor.JumpController.WantsToJump = true;
        Journal?.Emit("npc.jump", new { action = descending ? "descent" : beyond.HasValue ? "rail" : "jump", module.JumpSpeed }, landing);
        return true;
    }

    private Vector3 SteerPursuitJump(FirstPersonMovementModule module, float now)
    {
        var gap = Flat(leap.Landing - module.Position);
        if (!module.IsGrounded) leap.Airborne = true;
        float elapsed = now - leap.Started;
        if (leap.Descending ? PlatformExit.Finished(module.IsGrounded, leap.Airborne, elapsed,
                module.Position.y - FootOffset - leap.Landing.y) :
            elapsed > 1.5f || module.IsGrounded && (leap.Airborne || elapsed > .15f))
        {
            var size = new BodySize(module.CharController);
            var feet = module.Position - Vector3.up * size.Offset;
            bool landed = (leap.Airborne || leap.Descending) && module.IsGrounded && gap.sqrMagnitude < .24f &&
                Mathf.Abs(feet.y - leap.Landing.y) < .19f;
            if (landed && leap.Beyond is { } next && !module.Motor.InputLocked && !module.Motor.MovementLocked &&
                FindTop(next, next.y, out var support) && Mathf.Abs(support.y - next.y) < .1f &&
                SafeArc(feet, support, size, CurrentArc(module, size)))
            {
                BeginLeap(module, support, null, now);
                return Flat(support - module.Position).normalized;
            }
            Journal?.Emit("npc.jump", new { action = landed ? "land" : "miss" }, feet);
            if (!landed)
            {
                missedLanding = leap.Landing;
                avoidLandingUntil = now + 4f;
            }
            module.Motor.JumpController.WantsToJump = false;
            if (leap.Descending)
            {
                nextLearnedPath = now + 2.5f;
                ResetPathProgress();
            }
            leap = default;
            nextJump = now + (landed ? .16f : 1.25f);
            NextDecision = now;
            repath = rescanRoute = 0;
            walking = false;
            return Vector3.zero;
        }
        return JumpArc.AtLanding(gap.magnitude, module.MaxMovementSpeed, Time.fixedDeltaTime) ?
            Vector3.zero : gap.normalized;
    }
}

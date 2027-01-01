using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using MapGeneration;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using UnityEngine;
using NativeThrowable = InventorySystem.Items.ThrowableProjectiles.ThrowableItem;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private float lanternAfter;

    private bool TryLantern(Player target, float now)
    {
        if (now < lanternAfter || now < healUntil || preparing != 0 || target.Role == RoleTypeId.Scp106 ||
            area == null || area.Room.Zone == FacilityZone.Surface || WarheadWarning || evacuating) return false;
        foreach (var item in Player.Items)
        {
            if (item.Type != ItemType.SCP2176 || item.Base is not NativeThrowable lamp || lamp.PendingRemoval) continue;
            lanternAfter = now + .3f;
            if (!LanternWindow(target, lamp, false, out var aim)) return false;
            bool pursued = IsClosingIn(target) || now < threatenUntil || Intent == Intent.Retreat;
            float chance = LanternRules.Chance(profile.Intelligence, profile.SelfPreservation,
                Preference(item.Type), LooksLikeScp(target), pursued);
            if (chance <= 0f || Player.CurrentItem != item && random.NextDouble() >= chance)
            {
                lanternAfter = now + profile.Range(1.8f, 3.4f);
                return false;
            }
            if (!Equip(item, now) && Player.CurrentItem != item) return false;
            lanternAfter = now;
            flashTarget = aim;
            var back = Player.Position + Flat(Player.Position - target.Position).normalized * .85f;
            bool step = Service.Map.At(back) == area && CanWalkDirect(Player.Position, back, false, null);
            Set(Intent.Retreat, step ? back : null, aim: aim);
            if (now < equipUntil) return true;
            Prime(lamp);
            grenadePrimed = lamp.ThrowStopwatch.IsRunning;
            flashAfter = now + (grenadePrimed ? .25f : 1f);
            return grenadePrimed;
        }
        return false;
    }

    private bool IsClosingIn(Player target) => target.RoleBase is IFpcRole role &&
        Vector3.Dot(role.FpcModule.Motor.Velocity, Flat(Player.Position - target.Position).normalized) > 1.6f;

    private bool LanternWindow(Player target, NativeThrowable lamp, bool releasing, out Vector3 aim)
    {
        aim = default;
        if (area == null || ridingLift || crossing || approachLocked || Player.IsDisarmed || WarheadWarning ||
            evacuating || target.Role == RoleTypeId.Scp106 || Service.Map.At(Player) != area ||
            Service.Map.At(target) is not { } room || area.Room == room.Room) return false;
        foreach (var edge in area.Exits)
        {
            if (edge.To != room || edge.Lift != null || edge.Door is not { TargetState: true, ActiveLocks: 0 } door ||
                DoorIsBroken(door) || door is INonInteractableDoor { IgnoreLockdowns: true } ||
                door.GetExactState() < .9f || !CanInspect(edge.Entrance + Vector3.up, 16f)) continue;
            var eye = Player.Camera;
            var normal = edge.Across(1f) - edge.Entrance;
            var towardDoor = Flat(edge.Entrance - eye.position);
            var bearing = towardDoor.normalized;
            float facing = Vector3.Dot(normal, bearing);
            if (facing < .6f || Vector3.Dot(normal, towardDoor) < .85f) continue;
            float depth = Vector3.Dot(normal, target.Position - edge.Entrance);
            float closing = target.RoleBase is IFpcRole role ? -Vector3.Dot(normal, role.FpcModule.Motor.Velocity) : 0f;
            var settings = lamp.FullThrowSettings;
            var landing = edge.Entrance + bearing * (2.65f / facing);
            if (!FacilityMap.Floor(landing, out var floor) || Service.Map.At(floor + Vector3.up * .25f) != room) continue;
            var direction = eye.forward;
            var up = eye.up;
            if (!releasing)
            {
                var offset = floor - eye.position;
                if (!LanternRules.TryPitch(Flat(offset).magnitude, offset.y, settings.StartVelocity,
                        settings.UpwardsFactor, -Physics.gravity.y, out float pitch)) continue;
                direction = bearing * Mathf.Cos(pitch) + Vector3.up * Mathf.Sin(pitch);
                up = Vector3.up * Mathf.Cos(pitch) - bearing * Mathf.Sin(pitch);
                aim = eye.position + direction * offset.magnitude;
            }
            var velocity = (direction + up * (settings.UpwardsFactor * (1f - Mathf.Abs(direction.y)))) * settings.StartVelocity;
            if (!LanternImpact(edge, eye.position, velocity, out float flight)) continue;
            float windup = releasing ? 0f : lamp.ThrowingAnimTime * .8f + (Player.CurrentItem?.Base == lamp ? 0f : .33f);
            if (!LanternRules.CanContain(depth, closing, windup + flight)) continue;
            foreach (var other in Service.Scene)
            {
                if (other == Player || other == target || other.IsDestroyed || !other.IsAlive || !ProtectFromCrossfire(other) ||
                    !CanSeeTarget(other)) continue;
                if (Service.Map.At(other)?.Room == room.Room || (other.Position - edge.Entrance).sqrMagnitude < 5f) return false;
            }
            return !releasing || SafeToFire(target, towardDoor.magnitude + 3f);
        }
        return false;
    }

    private bool LanternImpact(FacilityMap.Passage edge, Vector3 start, Vector3 velocity, out float flight)
    {
        var previous = start;
        var normal = edge.Across(1f) - edge.Entrance;
        for (flight = .08f; flight < 1.6f; flight += .08f)
        {
            var point = start + velocity * flight + Physics.gravity * (.5f * flight * flight);
            var segment = point - previous;
            if (Physics.SphereCast(previous, .12f, segment.normalized, out var hit, segment.magnitude,
                    FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore))
                return Vector3.Dot(hit.point - edge.Entrance, normal) > 1.15f &&
                    (velocity + Physics.gravity * flight).sqrMagnitude >= 8.5f * 8.5f &&
                    Service.Map.At(hit.point + hit.normal * .15f) == edge.To;
            previous = point;
        }
        return false;
    }
}

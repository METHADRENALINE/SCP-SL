#if SCP_7019
using Interactables.Interobjects;
using InventorySystem;
using InventorySystem.Items.ThrowableProjectiles;
using Methadrenaline.Server.Core;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using RelativePositioning;
using UnityEngine;
using Room = LabApi.Features.Wrappers.Room;

namespace Methadrenaline.Server;

internal static class VulpesMovement
{
    private static readonly float[] Sidesteps = { 90, -90, 55, -55, 125, -125, 30, -30, 150, -150, 0, 180 };
    private static readonly float[] Retreats = { 0, 35, -35, 65, -65, 90, -90, 120, -120, 150, -150, 180 };
    private static readonly float[] Ahead = { 0, 12, -12 };
    private const float MaxBlastTravel = 12f;
    private const float MaxHeight = 2f;
    private const QueryTriggerInteraction IgnoreTriggers = QueryTriggerInteraction.Ignore;

    internal static bool TryDodge(ReferenceHub hub, Vector3 origin, VulpesThreat threat, float blastRadius = 0f,
        Vector3 shotDirection = default)
    {
        if (hub.roleManager.CurrentRole is not IFpcRole role || hub.connectionToClient == null) return false;
        if (!TryPosition(role.FpcModule, origin, threat, blastRadius, out var destination, shotDirection)) return false;
        role.FpcModule.ServerOverridePosition(destination);
        return true;
    }

    internal static bool TryTargetPosition(ReferenceHub shooter, out Vector3 position)
    {
        position = default;
        return shooter.roleManager.CurrentRole is HumanRole role &&
            role.FpcModule.ModuleReady && role.FpcModule.StateProcessor.CrouchPercent <= .01f &&
            (shooter.transform.lossyScale - Vector3.one).sqrMagnitude < .001f &&
            TryPosition(role.FpcModule, shooter.PlayerCameraReference.forward, null, 0f, out position);
    }

    private static bool TryPosition(FirstPersonMovementModule movement, Vector3 origin, VulpesThreat? threat,
        float blastRadius, out Vector3 position, Vector3 shotDirection = default)
    {
        position = default;
        bool practice = !threat.HasValue;
        if (!movement.ModuleReady || !movement.CharController || practice && !movement.IsGrounded) return false;
        byte waypoint = movement.RelativePosition.WaypointId;
        ElevatorChamber? cabin = null;
        if (WaypointBase.TryGetWaypoint<IMovableWaypoint>(waypoint, out var moving))
        {
            if (practice || moving is not ElevatorWaypoint) return false;
            cabin = moving.transform.GetComponent<ElevatorChamber>();
            if (cabin == null || !cabin.WorldspaceBounds.Contains(movement.Position)) return false;
        }

        var capsule = movement.CharController;
        var scale = capsule.transform.lossyScale;
        float radius = capsule.radius * Mathf.Max(scale.x, scale.z);
        float halfHeight = Mathf.Max(radius, capsule.height * scale.y * .5f);
        var center = capsule.transform.TransformPoint(capsule.center);
        int mask = FpcStateProcessor.Mask;
        var feet = center - Vector3.up * halfHeight;
        if (!Physics.Raycast(feet + Vector3.up * .15f, Vector3.down, out var floor,
                practice ? .3f : MaxHeight + .2f, mask, IgnoreTriggers) ||
            floor.normal.y < (practice ? .92f : .65f)) return false;
        float height = practice ? 0f : Mathf.Max(0, feet.y - floor.point.y);
        var bottom = floor.point + Vector3.up * (radius + Mathf.Max(.025f, height));
        var top = center + Vector3.up * (halfHeight - radius);
        bool touching = Physics.CheckCapsule(bottom, top, radius, mask, IgnoreTriggers);
        if (practice && touching) return false;

        var away = threat.HasValue ? center - origin : origin;
        bool bullet = threat == VulpesThreat.Bullet;
        if (bullet) shotDirection = (shotDirection.sqrMagnitude > .001f ? shotDirection : away).normalized;
        away.y = 0;
        var forward = bullet ? new Vector3(shotDirection.x, 0, shotDirection.z) : away;
        forward = forward.sqrMagnitude > .001f ? forward.normalized : Vector3.forward;
        float side = Random.value < .5f ? 1f : -1f;
        bool blast = threat == VulpesThreat.Blast;
        if (blast && blastRadius <= 0f)
        {
            if (!InventoryItemLoader.TryGetItem<ThrowableItem>(ItemType.GrenadeHE, out var item) ||
                item.Projectile is not ExplosionGrenade grenade) return false;
            blastRadius = grenade.MaxRadius;
        }

        var (angles, minimum, preferred) = threat switch
        {
            VulpesThreat.Bullet => (Sidesteps, .55f, Random.Range(.95f, 1.55f)),
            VulpesThreat.Melee or VulpesThreat.Flash => (Retreats, 2.5f, Random.Range(2.5f, 3.5f)),
            VulpesThreat.Blast => (Retreats, .7f, 0f),
            _ => (Ahead, 3f, 6f)
        };
        float safeRadius = blastRadius + radius + .1f;
        Vector3 fallback = default;
        float best = -1;
        foreach (float angle in angles)
        {
            var direction = Quaternion.AngleAxis(side * angle, Vector3.up) * forward;
            float distance = preferred;
            if (blast)
            {
                float projection = Vector3.Dot(direction, away);
                float square = safeRadius * safeRadius - away.sqrMagnitude + projection * projection;
                distance = Mathf.Clamp(Mathf.Sqrt(Mathf.Max(0, square)) - projection, minimum, MaxBlastTravel);
            }
            if (TryMove(direction, distance, out position)) return true;
        }

        if (!practice && cabin == null)
        {
            if (height > .45f && TryMove(Vector3.down, height - .04f, out position)) return true;
            float rise = MaxHeight - height;
            if (rise > .4f)
            {
                var up = Vector3.up * rise;
                var lateral = Vector3.Cross(Vector3.up, forward) * side;
                if (TryMove(Vector3.up, rise, out position) ||
                    TryMove((up + lateral).normalized, (up + lateral).magnitude, out position) ||
                    TryMove((up - lateral).normalized, (up - lateral).magnitude, out position)) return true;
            }
        }
        position = fallback;
        return best >= 0;

        bool TryMove(Vector3 direction, float distance, out Vector3 result)
        {
            result = default;
            if (Physics.CapsuleCast(bottom, top, radius, direction, out var wall, distance, mask, IgnoreTriggers))
                distance = wall.distance - .06f;
            if (distance < (practice ? minimum : .32f)) return false;
            var offset = direction * distance;
            var destination = movement.Position + offset;
            if (touching && Physics.Linecast(center, center + offset, mask, IgnoreTriggers)) return false;
            if (Physics.CheckCapsule(bottom + offset, top + offset, radius + .01f, mask, IgnoreTriggers)) return false;
            float depth = practice ? .12f : Mathf.Max(.5f, height + offset.y + .15f);
            if (!Supported(floor.point + Vector3.up * height, offset, radius, depth, mask, practice)) return false;
            var relative = new RelativePosition(destination);
            if (relative.OutOfRange || relative.WaypointId == 0) return false;
            if (cabin != null)
            {
                if (relative.WaypointId != waypoint || !cabin.WorldspaceBounds.Contains(destination)) return false;
            }
            else if (WaypointBase.TryGetWaypoint<IMovableWaypoint>(relative.WaypointId, out _) ||
                     Room.GetRoomAtPosition(destination) == null) return false;

            float score = distance;
            bool clear = distance >= minimum;
            if (bullet)
            {
                score = ShotClearance(center + offset - origin, shotDirection, halfHeight - radius);
                clear = clear && score > radius + .12f;
            }
            else if (!practice)
            {
                score = (center + offset - origin).sqrMagnitude;
                clear = blast
                    ? score >= safeRadius * safeRadius - .01f ||
                      Physics.Linecast(center + offset, origin, ThrownProjectile.HitBlockerMask, IgnoreTriggers)
                    : clear && score >= minimum * minimum;
                if (!clear && score < (center - origin).sqrMagnitude) return false;
            }
            if (clear)
            {
                result = destination;
                return true;
            }
            if (score > best)
            {
                best = score;
                fallback = destination;
            }
            return false;
        }
    }

    internal static float ShotClearance(Vector3 delta, Vector3 ray, float halfSegment) =>
        VulpesFocus.Clearance(delta.x, delta.y, delta.z, ray.x, ray.y, ray.z, halfSegment);

    private static bool Supported(Vector3 start, Vector3 offset, float radius, float depth, int mask, bool practice)
    {
        var end = start + offset;
        var edge = (practice ? offset.normalized : Vector3.right) * (radius * .85f);
        var side = Vector3.Cross(Vector3.up, edge);
        if (!Level(end) || !Level(end + edge) || !Level(end - edge) ||
            !Level(end + side) || !Level(end - side)) return false;
        float distance = new Vector2(offset.x, offset.z).magnitude;
        for (float step = .45f; step < distance; step += .45f)
            if (!Level(start + offset * (step / distance))) return false;
        return true;

        bool Level(Vector3 point) =>
            Physics.Raycast(point + Vector3.up * .06f, Vector3.down, out var hit, depth, mask, IgnoreTriggers) &&
            hit.normal.y >= (practice ? .92f : .65f);
    }
}
#endif

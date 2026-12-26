#if SCP_7019
using System.Linq;
using Interactables.Interobjects;
using LabApi.Features.Wrappers;
using MapGeneration;
using PlayerRoles;
using UnityEngine;

namespace Methadrenaline.Server;

internal sealed partial class Vulpes
{
    private int counterFrame = -1;
    private bool counterAvailable;

    internal static bool HasLivingStatue() =>
        RoundParticipants.All.Any(p => p.Role == RoleTypeId.Scp173 && p.IsAlive);

    internal static bool CanDodge(ReferenceHub hub) => IsActive(hub) && active!.HasCounter();

    private bool HasCounter()
    {
        int frame = Time.frameCount;
        if (counterFrame != frame)
        {
            counterAvailable = HasAccessibleMicro() || HasLivingStatue();
            counterFrame = frame;
        }
        return counterAvailable;
    }

    private static bool HasAccessibleMicro()
    {
        foreach (var weapon in MicroHIDItem.Dictionary.Values)
        {
            if (weapon.IsDestroyed || weapon.CurrentOwner is not { IsDestroyed: false, IsAlive: true } owner) continue;
            var zone = owner.Zone;
            if (zone == FacilityZone.None) zone = RoomUtils.GetLastKnownZone(owner.ReferenceHub);
            if (Accessible(zone, owner.Position)) return true;
        }
        foreach (var pickup in MicroHIDPickup.Dictionary.Values)
        {
            if (pickup.IsDestroyed) continue;
            if (!pickup.IsSpawned)
            {
                var chamber = pickup.Base.GetComponentInParent<MapGeneration.Distributors.LockerChamber>();
                if (chamber == null || !chamber.ToBeSpawned.Contains(pickup.Base)) continue;
            }
            var position = pickup.Position;
            if (Accessible(RoomUtils.GetZone(position), position)) return true;
        }
        return false;
    }

    private static bool Accessible(FacilityZone zone, Vector3 position)
    {
        if (Warhead.BaseController is { AlreadyDetonated: true })
        {
            if (zone != FacilityZone.Surface) return false;
            foreach (var lift in ElevatorChamber.AllChambers)
                if (lift.WorldspaceBounds.Contains(position)) return false;
            return true;
        }
        return zone is FacilityZone.Surface or FacilityZone.Entrance or FacilityZone.HeavyContainment ||
            zone == FacilityZone.LightContainment && !Decontamination.IsDecontaminating;
    }
}
#endif

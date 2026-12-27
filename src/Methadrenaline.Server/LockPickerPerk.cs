using Interactables.Interobjects.DoorUtils;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Enums;
using LabApi.Features.Wrappers;
using SwiftArcadeMode.Features;

namespace Methadrenaline.Server;

internal sealed class LockPickerPerk(PerkInventory inventory) : PerkBase(inventory)
{
    private const DoorLockReason ScpLocks = DoorLockReason.Regular079 | DoorLockReason.Lockdown079 | DoorLockReason.Lockdown2176;

    public override string Name => "Lock Picker";
    public override string Description => "Open keycard doors, lockers and generators, and bypass SCP door locks.";

    internal static void Register()
    {
        var preview = new LockPickerPerk(new PerkInventory(null));
        PerkManager.RegisteredPerks["lockpicker"] = new PerkAttribute("LockPicker", Rarity.Legendary)
        {
            Perk = typeof(LockPickerPerk),
            Profile = new PerkManager.PerkProfile(Rarity.Legendary, preview.Name, preview.Description),
        };
    }

    public override void Init()
    {
        PlayerEvents.InteractingDoor += InteractingDoor;
        PlayerEvents.InteractingLocker += InteractingLocker;
        PlayerEvents.UnlockingGenerator += UnlockingGenerator;
    }

    public override void Remove()
    {
        PlayerEvents.InteractingDoor -= InteractingDoor;
        PlayerEvents.InteractingLocker -= InteractingLocker;
        PlayerEvents.UnlockingGenerator -= UnlockingGenerator;
    }

    internal static bool Allows(Door door) => door is not ElevatorDoor &&
        door.DoorName is not (DoorName.Hcz079FirstGate or DoorName.Hcz079SecondGate) &&
        (door.LockReason & ~ScpLocks) == 0;

    private void InteractingDoor(PlayerInteractingDoorEventArgs ev)
    {
        if (ev.Player == Player && ev.IsAllowed && !ev.CanOpen && !ev.Door.IsOpened && Allows(ev.Door))
            ev.CanOpen = true;
    }

    private void InteractingLocker(PlayerInteractingLockerEventArgs ev)
    {
        if (ev.Player == Player && ev.IsAllowed && !ev.Chamber.IsOpen) ev.CanOpen = true;
    }

    private void UnlockingGenerator(PlayerUnlockingGeneratorEventArgs ev)
    {
        if (ev.Player == Player && ev.IsAllowed) ev.CanOpen = true;
    }
}

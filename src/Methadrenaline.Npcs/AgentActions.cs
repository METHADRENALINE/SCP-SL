using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using CustomPlayerEffects;
using InventorySystem;
using Interactables.Interobjects;
using Interactables.Interobjects.DoorButtons;
using Interactables.Interobjects.DoorUtils;
using InventorySystem.Items;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Firearms.Attachments;
using InventorySystem.Items.ToggleableLights;
using Interactables;
using InventorySystem.Searching;
using LabApi.Features.Enums;
using LabApi.Features.Wrappers;
using MapGeneration;
using Methadrenaline.Server;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps.Scp049;
using PlayerRoles.PlayableScps.Scp049.Zombies;
using PlayerRoles.PlayableScps.Scp079;
using PlayerRoles.PlayableScps.Scp079.Cameras;
using PlayerRoles.PlayableScps.Scp079.Pinging;
using PlayerRoles.PlayableScps.Scp096;
using PlayerRoles.PlayableScps.Scp106;
using PlayerRoles.PlayableScps.Scp1507;
using PlayerRoles.PlayableScps.Scp173;
using PlayerRoles.PlayableScps.Scp3114;
using PlayerRoles.PlayableScps.Scp939;
using PlayerRoles.Subroutines;
using RelativePositioning;
using SwiftArcadeMode.Features;
using SwiftArcadeMode.Features.Humans.Perks;
using SwiftArcadeMode.Features.Humans.Perks.Content;
using UnityEngine;
using Utils.Networking;
using MicroStand = InventorySystem.Items.MicroHID.MicroHIDPedestal;
using NativeThrowable = InventorySystem.Items.ThrowableProjectiles.ThrowableItem;

namespace Methadrenaline.Npcs;

internal static class UsefulLoot
{
    internal static ItemCategory Category(ItemType type) =>
        type.TryGetTemplate(out ItemBase template) && template != null ? template.Category : ItemCategory.None;

    internal static bool IsCard(ItemType type) => type == ItemType.SurfaceAccessPass || Category(type) == ItemCategory.Keycard;

    internal static bool IsUseful(ItemType type) => type is ItemType.SurfaceAccessPass or ItemType.Radio or ItemType.MicroHID
        or ItemType.Jailbird or ItemType.SCP1509 or ItemType.Medkit or ItemType.Painkillers or ItemType.SCP500
        or ItemType.Adrenaline or ItemType.SCP207 or ItemType.AntiSCP207 or ItemType.SCP268 or ItemType.SCP1853
        or ItemType.SCP1344 or ItemType.SCP330 or ItemType.SCP018 or ItemType.SCP2176 or ItemType.SCP244a
        or ItemType.SCP244b or ItemType.Scp021J or ItemType.GrenadeHE or ItemType.GrenadeFlash or ItemType.Flashlight
        or ItemType.Lantern or ItemType.Snowball or ItemType.Coal or ItemType.SpecialCoal or ItemType.ParticleDisruptor
        or ItemType.GunSCP127 or ItemType.SCP1576 or ItemType.SCP1507Tape ||
        Category(type) is ItemCategory.Keycard or ItemCategory.Firearm or ItemCategory.Armor or ItemCategory.Ammo;
}

internal sealed partial class Agent
{
    private static readonly Dictionary<ushort, DoorPermissionFlags>? CustomCardPermissions =
        AccessTools.Field(typeof(InventorySystem.Items.Keycards.CustomPermsDetail), "CustomPermissions")?.GetValue(null)
        as Dictionary<ushort, DoorPermissionFlags>;
    private static readonly Action<AutomaticActionModule> ProcessAutomatic =
        AccessTools.MethodDelegate<Action<AutomaticActionModule>>(AccessTools.Method(typeof(AutomaticActionModule), "UpdateServer"));
    private static readonly Action<PumpActionModule> ProcessPump =
        AccessTools.MethodDelegate<Action<PumpActionModule>>(AccessTools.Method(typeof(PumpActionModule), "UpdateServer"));
    private static readonly Action<NetworkConnection, FlashlightNetworkHandler.FlashlightMessage> ToggleFlashlight =
        AccessTools.MethodDelegate<Action<NetworkConnection, FlashlightNetworkHandler.FlashlightMessage>>(
            AccessTools.Method(typeof(FlashlightNetworkHandler), "ServerProcessMessage"));
    private static readonly Action<NativeThrowable> Prime =
        AccessTools.MethodDelegate<Action<NativeThrowable>>(AccessTools.Method(typeof(NativeThrowable), "ServerProcessInitiation"));
    private static readonly Action<NativeThrowable, bool, Vector3, Quaternion, Vector3> Release =
        AccessTools.MethodDelegate<Action<NativeThrowable, bool, Vector3, Quaternion, Vector3>>(
            AccessTools.Method(typeof(NativeThrowable), "ServerProcessThrowConfirmation"));
    private static readonly AccessTools.FieldRef<Scp079ScannerTeamFilterSelector, Team[]> ScanTeams =
        AccessTools.FieldRefAccess<Scp079ScannerTeamFilterSelector, Team[]>("_availableFilters");
    private static readonly System.Reflection.FieldInfo ScanZones =
        AccessTools.Field(typeof(Scp079ScannerZoneSelector), "AllZones");

    private readonly List<KeycardItem> cards = new(3);
    private readonly Dictionary<ushort, float> ignoredLoot = new();
    private Pickup? searching;
    private Vector3 lastSeenSupply;
    private Vector3? openedShelf;
    private float inspectShelfUntil;
    private bool openedDisplay;
    private static readonly List<Collider> WeaponShapes = new(4);
    private readonly Dictionary<LockerChamber, float> skippedChambers = new();
    private readonly List<(LockerChamber Chamber, Vector3 Point, float Until, bool Open)> spottedStorage = new();
    private readonly Dictionary<Locker, float> passedCabinets = new();
    private Locker? checkingLocker;
    private float checkCompartmentsUntil;
    private ISearchCompletor? search;
    private float finishSearch;
    private ushort equipped;
    private bool grenadePrimed;
    private Vector3 flashTarget;
    private float equipUntil, attackAfter, flashAfter, healUntil, lootUntil, lockerUntil, nextLootScan, nextLockerScan;
    private int burst;
    private Workstation? bench;
    private float nextTuning, tuneUntil;
    private ushort tunedSerial;
    private static readonly Action<NetworkConnection, AttachmentsChangeRequest> ChangeAttachments =
        AccessTools.MethodDelegate<Action<NetworkConnection, AttachmentsChangeRequest>>(
            AccessTools.Method(typeof(AttachmentsServerHandler), "ServerReceiveChangeRequest"));
    private FacilityZone? scannedZone;

    private void ResetActions()
    {
        CancelSearch();
        perkPreference = null;
        pursuit = default;
        checkBehindAt = 0;
        ResetPerkTactics();
        turretAim = null;
        nextAim = 0;
        nextAid = aidUntil = splitUntil = 0;
        nextBowl = 0;
        candyBowl = null;
        patient = null;
        ignoredLoot.Clear();
        skippedChambers.Clear();
        spottedStorage.Clear();
        passedCabinets.Clear();
        checkingLocker = null;
        checkCompartmentsUntil = 0;
        openedShelf = null;
        openedDisplay = false;
        inspectShelfUntil = 0f;
        equipped = 0;
        grenadePrimed = false;
        lanternAfter = 0;
        ResetEquipment();
        equipUntil = attackAfter = flashAfter = healUntil = lootUntil = 0;
        lockerUntil = nextLootScan = nextLockerScan = 0;
        nextAbility = nextObjectiveUse = finishCloud = finishDance = 0;
        refineAgainAt = 0;
        refinementCycles = 0;
        ResetWarhead();
        plannedControl = null;
        controlStand = null;
        scannedZone = null;
        focusRequested = false;
        rageExit = null;
        rageGoal = null;
        nextRageRoute = 0;
        dogAmbushUntil = dogRetryAt = nextOldManGround = lostGroundAt = 0;
        lastSafeGround = null;
        burst = 0;
        bench = null;
        nextTuning = tuneUntil = 0;
        tunedSerial = 0;
    }

    private bool TryTuneGun(float now)
    {
        if (!tunesWeapons || bench == null && now < nextTuning) return false;
        var gun = FindGun(ordinaryOnly: true);
        if (bench == null)
        {
            nextTuning = now + profile.Range(12f, 26f);
            if (gun == null || !gun.Attachments.Any() || gun.Serial == tunedSerial || random.NextDouble() > .35f + .5f * profile.Curiosity) return false;
            float best = 12f * 12f;
            foreach (var candidate in Workstation.List)
            {
                var control = candidate.BaseController.ActivateCollider;
                float square = (control.transform.position - Player.Position).sqrMagnitude;
                if (square >= best || Service.Map.At(control.transform.position) != area || !CanSeeControl(control.transform.position)) continue;
                bench = candidate;
                best = square;
            }
            tuneUntil = now + 6f;
        }
        if (bench == null) return false;
        if (gun == null || now > tuneUntil || !bench.BaseController ||
            RecentlyFailed(bench.BaseController.ActivateCollider.transform.position, now) || bench.KnownUser is { } user && user != Player)
        { bench = null; return false; }
        var panel = bench.BaseController.ActivateCollider;
        if (!bench.IsInRange(Player) || !CanReach(panel))
        {
            if (FindControlStand(panel, now) is not { } stand || RecentlyFailed(stand, now)) { bench = null; return false; }
            Set(Intent.Objective, stand, aim: panel.transform.position);
            return true;
        }
        Set(Intent.Objective, null, aim: panel.transform.position);
        if (!Equip(gun, now)) return true;
        if (bench.Status == WorkstationController.WorkstationStatus.Offline && now >= useAfter && PressControl(panel))
            useAfter = now + 1f;
        if (bench.Status != WorkstationController.WorkstationStatus.Online) return true;
        var options = gun.Attachments.Where(a => !a.IsEnabled && a.Name is AttachmentName.Foregrip or
            AttachmentName.MuzzleBrake or AttachmentName.DotSight or AttachmentName.HoloSight or
            AttachmentName.RecoilReducingStock or AttachmentName.SoundSuppressor).ToArray();
        int first = options.Length == 0 ? 0 : random.Next(options.Length);
        for (int offset = 0; offset < options.Length; offset++)
        {
            var part = options[(first + offset) % options.Length];
            var names = gun.ActiveAttachments.Where(a => a.Slot != part.Slot).Select(a => a.Name).Append(part.Name).ToArray();
            uint code = gun.ValidateAttachmentsCode(names);
            if (code != gun.AttachmentsCode && gun.CheckAttachmentsCode(code))
            {
                Command(reader => ChangeAttachments(Player.ReferenceHub.connectionToClient, new AttachmentsChangeRequest(reader)),
                    writer => { writer.WriteUShort(gun.Serial); writer.WriteUInt(code); });
                if (gun.AttachmentsCode == code)
                {
                    tunedSerial = gun.Serial;
                    Journal?.Emit("npc.attachment", new { item = gun.Type.ToString(), gun.Serial, attachment = part.Name.ToString(), code });
                    Service.RecordInteraction();
                }
                break;
            }
        }
        bench = null;
        return false;
    }

    private bool Equip(Item item, float now)
    {
        if (Player.CurrentItem != item)
        {
            if (now < equipUntil || grenadePrimed || Player.CurrentItem?.Base is { AllowHolster: false }) return false;
            Player.CurrentItem = item;
            if (Player.CurrentItem != item) return false;
            equipped = item.Serial;
            equipUntil = now + .33f;
            Journal?.Emit("npc.equip", new { item = item.Type.ToString(), item.Serial });
            return false;
        }
        if (equipped != item.Serial)
        {
            equipped = item.Serial;
            equipUntil = now + .24f;
        }
        return now >= equipUntil;
    }

    private void RefreshCards()
    {
        cards.Clear();
        carriedMap = null;
        foreach (var item in Player.Items)
        {
            if (item is not KeycardItem card) continue;
            if (RoundParticipants.IsSiteMap(card.Type, card.Serial)) carriedMap = card;
            else cards.Add(card);
        }
    }

    private KeycardItem? CardFor(DoorPermissionsPolicy permissions, IDoorPermissionRequester? requester)
    {
        if (Player.IsDisarmed) return null;
        foreach (var card in cards)
            if (card.Type != ItemType.SurfaceAccessPass && permissions.CheckPermissions(card.Base, requester, out _)) return card;
        foreach (var card in cards)
            if (card.Type == ItemType.SurfaceAccessPass && permissions.CheckPermissions(card.Base, requester, out _)) return card;
        return null;
    }

    private bool HasAccess(DoorPermissionsPolicy permissions, IDoorPermissionRequester requester)
    {
        if (permissions.RequiredPermissions == 0) return true;
        if (Player.IsSCP) return permissions.CheckPermissions(Player.ReferenceHub, requester, out _);
        if (!Player.IsDisarmed && (requester is DoorVariant door
                ? RoundParticipants.CanPickLock(Player, door)
                : requester is MapGeneration.Distributors.LockerChamber && RoundParticipants.HasLockPicker(Player))) return true;
        return CardFor(permissions, requester) != null;
    }

    private bool HasBlockingLock(DoorVariant door) => door.ActiveLocks != 0 &&
        (Player.IsDisarmed || !RoundParticipants.CanPickLock(Player, door));

    private bool TryOpen(DoorVariant door, float now)
    {
        if (door.TargetState || DoorIsBroken(door) || CanPhaseDoor(door)) return true;
        if (Player.Role == RoleTypeId.Scp106) return false;
        if (YieldAirlock(door, now)) return true;
        if (HasBlockingLock(door)) return false;
        door = Service.Map.ReaderFor(door);
        if (door is Interactables.Interobjects.CheckpointDoor panel && (panel.CurSequence != 0 || panel.TargetState)) return true;
        if (HasBlockingLock(door)) return false;
        if (!InteractableCollider.AllInstances.TryGetValue(door, out var controls)) return false;
        bool wantButton = PreferButton(door, now);
        InteractableCollider? chosen = null;
        Vector3 aim = default;
        float distance = float.PositiveInfinity;
        for (int pass = 0; pass < 2 && chosen == null; pass++)
        {
            bool chooseButton = pass == 0 ? wantButton : !wantButton;
            foreach (var control in controls.Values)
            {
                if ((control is ButtonVariant) != chooseButton || !AimAtControl(control, out var point)) continue;
                float square = (point - Player.Camera.position).sqrMagnitude;
                if (square < distance) (chosen, distance, aim) = (control, square, point);
            }
        }
        if (chosen == null) return false;
        var permissions = door.PermissionsPolicy;
        if (permissions.RequiredPermissions != 0 && Player.IsHuman &&
            (Player.IsDisarmed || !RoundParticipants.CanPickLock(Player, door)))
        {
            var card = CardFor(permissions, door);
            if (card == null) return false;
            nextMapEquip = Mathf.Max(nextMapEquip, now + 3f);
            if (!Equip(card, now)) return Player.CurrentItem == card;
        }
        if (!PressControl(chosen, aim)) return true;
        useAfter = now + .35f;
        Journal?.Emit("npc.door", new
        {
            id = door.netId, opened = door.TargetState, button = chosen.ColliderId, surface = chosen is ButtonVariant ? "panel" : "leaf",
            access = permissions.RequiredPermissions.ToString(),
            held = Player.CurrentItem?.Type.ToString()
        }, door.transform.position);
        if (door.TargetState)
        {
            if (permissions.RequiredPermissions != 0 && Player.CurrentItem is KeycardItem)
                readyWeaponAt = now + profile.Range(.32f, .85f);
            NoteDoorUse(door, now);
            Service.RecordDoorOpened();
            TrackOpenedDoor(door, now);
        }
        return door.TargetState;
    }

    private bool TryHeal(float now)
    {
        if (visibleEnemy != null || pursuit.Active(now)) return false;
        if (now < healUntil)
        {
            if (recoveryItem == 0 || Player.CurrentItem is { } held && held.Serial == recoveryItem &&
                held.Base is InventorySystem.Items.Usables.UsableItem { IsUsing: true })
            {
                MoveDuringTreatment(now);
                return true;
            }
            healUntil = 0;
        }
        if (preparing != recoveryItem) recoveryItem = 0;
        if (Player.IsDisarmed || threatenUntil > now) return false;
        if (WantsTreatment() && TryUseAid(now)) return true;
        if (RoundParticipants.HasPerks && TryPerkAid(now)) return true;
        return TryPreparation(now);
    }

    private void UseFlashlight(float now)
    {
        if (passage is { Door: { TargetState: false } } edge && (edge.Entrance - Player.Position).sqrMagnitude < 9f) return;
        var item = Player.Items.FirstOrDefault(i => i.Type is ItemType.Flashlight or ItemType.Lantern);
        if (item?.Base is ToggleableLightItemBase { IsEmittingLight: false } && Equip(item, now))
            ToggleFlashlight(Player.ReferenceHub.connectionToClient, new FlashlightNetworkHandler.FlashlightMessage(item.Serial, true));
    }

    private float LootScore(Pickup pickup, bool needAccess)
    {
        var type = pickup.Type;
        if (RoundParticipants.Mode == "hideandseek")
            return type == ItemType.SCP268 && !Player.Items.Any(item => item.Type == type) ? 18f : 0f;
        if (Cries.Hunting && type is not (ItemType.MicroHID or ItemType.ParticleDisruptor) &&
            UsefulLoot.Category(type) is not (ItemCategory.Firearm or ItemCategory.Ammo)) return 0f;
        if (RoundParticipants.IsSiteMap(type, pickup.Serial))
        {
            if (carriedMap != null || Player.IsInventoryFull) return 0;
            if (!mapInterest.TryGetValue(pickup.Serial, out bool interested))
                mapInterest[pickup.Serial] = interested = random.NextDouble() < .45;
            return interested ? 22f : 0f;
        }
        if (UsefulLoot.IsCard(type))
        {
            if (!type.TryGetTemplate(out InventorySystem.Items.Keycards.KeycardItem card)) return 0;
            var flags = type == ItemType.SurfaceAccessPass ? DoorPermissionFlags.ExitGates :
                card.Customizable && CustomCardPermissions != null && CustomCardPermissions.TryGetValue(pickup.Serial, out var custom)
                    ? custom : card.GetPermissions(null);
            if (type == ItemType.SurfaceAccessPass && cards.Any(item => item.Type == type)) return 0;
            if (flags == DoorPermissionFlags.None || cards.Any(i => (i.Permissions & flags) == flags)) return 0;
            float value = 12f;
            bool unlocksGate = (flags & DoorPermissionFlags.ExitGates) != 0;
            if (unlocksGate) value += 18f;
            if ((flags & DoorPermissionFlags.Checkpoints) != 0) value += 11f;
            if (unlocksGate && Player.Role is RoleTypeId.ClassD or RoleTypeId.Scientist &&
                !Carries(DoorPermissionFlags.ExitGates)) return value + 5f * profile.SelfPreservation;
            return needAccess ? value : value * .38f;
        }
        if (type == ItemType.Coin && RoundParticipants.HasPerks && PerkSpawner.PerkPickups.TryGetValue(pickup.Serial, out var perk))
            return PerkScore(pickup.Serial, perk);
        return EquipmentInterest(pickup);
    }

    private bool InspectingDisplay(Vector3 weapon, float now) =>
        openedDisplay && openedShelf is { } shelf && AgentEquipmentRules.InspectingDisplay(now, inspectShelfUntil,
            (shelf - Player.Position).sqrMagnitude, (weapon - shelf).sqrMagnitude);

    private bool ContinueWeaponSearch(float now)
    {
        if (Player.IsDisarmed || visibleEnemy != null || now < threatenUntil || now < dodgeUntil || evacuating) return false;
        if (supplies is { IsDestroyed: false, Type: ItemType.MicroHID or ItemType.GunSCP127 })
            return TryLoot(now, false, allowAlternative: false);
        if (supplies != null || !openedDisplay || now >= inspectShelfUntil || openedShelf is not { } shelf ||
            (shelf - Player.Position).sqrMagnitude >= 9f) return false;
        return TryLoot(now, false, displayOnly: true) || TryLocker(now);
    }

    private bool YieldToOpener(Vector3 weapon, float now)
    {
        foreach (var other in Service.Scene)
        {
            if (other == Player || other.IsDestroyed || !other.IsNpc || !other.IsHuman || other.IsDisarmed ||
                other.Faction != Player.Faction || Distrust(other) || (other.Position - weapon).sqrMagnitude > 16f) continue;
            if (Service.Find(other.ReferenceHub) is { Intent: Intent.Loot } teammate &&
                teammate.InspectingDisplay(weapon, now) && CanSeeTarget(other)) return true;
        }
        return false;
    }

    private bool TryLoot(float now, bool needAccess, bool allowAlternative = true, bool displayOnly = false)
    {
        if (Player.IsDisarmed) { CancelSearch(); return false; }
        if (supplies != null && now > lootUntil)
        {
            if (!supplies.IsDestroyed) ignoredLoot[supplies.Serial] = now + 15f;
            CancelSearch();
            supplies = null;
        }
        if (supplies == null)
        {
            if (!allowAlternative || now < nextLootScan) return false;
            nextLootScan = now + (openedDisplay && now < inspectShelfUntil ? .14f : profile.Range(.32f, .52f));
            float best = 1.5f;

            foreach (var pickup in area!.Loot)
            {
                if (pickup.IsDestroyed || !pickup.IsSpawned ||
                    displayOnly && pickup.Type is not (ItemType.MicroHID or ItemType.GunSCP127) ||
                    ignoredLoot.TryGetValue(pickup.Serial, out float retry) && retry > now) continue;
                float square = (pickup.Position - Player.Position).sqrMagnitude;
                bool accessCard = needAccess && UsefulLoot.IsCard(pickup.Type);
                if (square > (accessCard ? 38f * 38f : 16f * 16f) ||
                    accessCard && Mathf.Abs(pickup.Position.y - Player.Position.y) > 4f) continue;
                if (!SeesPickup(pickup)) continue;
                if (square > 5.2f && area.Exits.Exists(edge => edge.Lift != null &&
                    edge.Lift.WorldspaceBounds.Contains(pickup.Position + Vector3.up * .25f))) continue;
                RememberLoot(pickup, now);
                if (pickup.IsInUse || pickup.IsLocked || !Service.Refinement.AllowsLoot(this, pickup)) continue;
                float value = LootScore(pickup, needAccess);
                if (value <= 0f) continue;
                if (pickup.Type == ItemType.GunSCP127)
                {
                    if (InspectingDisplay(pickup.Position, now)) value += 14f;
                    else if (YieldToOpener(pickup.Position, now)) continue;
                }
                value -= Mathf.Sqrt(square) * .63f;
                if (value <= best || !MakeRoomFor(pickup.Type, now, false)) continue;
                best = value;
                supplies = pickup;
                lastSeenSupply = pickup.Position;
            }
            lootUntil = now + 9f;
            if (supplies is { Type: ItemType.MicroHID }) lootUntil += supplies.Base.SearchTimeForPlayer(Player.ReferenceHub);
            if (supplies?.Type is ItemType.MicroHID or ItemType.GunSCP127)
                leaveAfter = Mathf.Max(leaveAfter, now + 4f);
            if (supplies != null)
                Journal?.Emit("npc.loot", new { item = supplies.Type.ToString(), supplies.Serial, score = best, needAccess }, lastSeenSupply);
        }
        if (supplies is not { } target) return false;
        var aim = lastSeenSupply;
        bool visible = !target.IsDestroyed && target.IsSpawned && SeesPickup(target, out aim);
        if (visible) lastSeenSupply = target.Position;
        Vector3 position = lastSeenSupply;
        if (!visible && CanInspect(position + Vector3.up * .06f, SightRange()))
        {
            ForgetSupply(position);
            supplies = null;
            CancelSearch();
            return false;
        }
        if (!visible || (Player.Position - position).sqrMagnitude > 5.2f)
        {
            CancelSearch();
            bool nearby = (Player.Position - position).sqrMagnitude < 2f;
            if (nearby) lootUntil = Mathf.Min(lootUntil, now + .85f);
            Set(Intent.Loot, nearby ? null : position, aim: visible ? aim : position);
            return true;
        }

        Set(Intent.Loot, null, quiet: true, aim: aim);
        if (target.Type == ItemType.Coin && (!RoundParticipants.HasPerks ||
            !PerkSpawner.PerkPickups.TryGetValue(target.Serial, out var offered) || PerkScore(target.Serial, offered) <= 0))
        {
            CancelSearch();
            supplies = null;
            return false;
        }
        if (searching == null)
        {
            if (target.Type is ItemType.MicroHID or ItemType.GunSCP127 &&
                Vector3.Dot(Player.Camera.forward, (aim - Player.Camera.position).normalized) < .95f) return true;
            if (target.IsInUse || target.IsLocked || !Service.Refinement.AllowsLoot(this, target) ||
                Player.ReferenceHub.interCoordinator.AnyBlocker(BlockedInteraction.GrabItems) ||
                !MakeRoomFor(target.Type, now, true))
            {
                ignoredLoot[target.Serial] = now + 5f;
                supplies = null;
                return false;
            }
            search = target.Base.GetSearchCompletor(Player.ReferenceHub.searchCoordinator, 6f);
            if (!search.ValidateStart())
            {
                ignoredLoot[target.Serial] = now + 10f;
                supplies = null;
                search = null;
                return false;
            }
            target.IsInUse = true;
            searching = target;
            finishSearch = now + Math.Max(.2f, target.Base.SearchTimeForPlayer(Player.ReferenceHub));
        }
        else if (now >= finishSearch)
        {
            ushort serial = target.Serial;
            if (search!.ValidateUpdate() && Service.Refinement.AllowsLoot(this, target))
            {
                search.Complete();
                if (target.IsDestroyed || !target.IsSpawned || Player.Items.Any(i => i.Serial == serial))
                {
                    ForgetSupply(position);
                    if (InspectingDisplay(position, now)) openedShelf = null;
                }
            }
            CancelSearch();
            ignoredLoot[serial] = now + 10f;
            supplies = null;
        }
        return true;
    }

    private bool InView(Vector3 delta) =>
        delta.sqrMagnitude <= SightRange() * SightRange() &&
        Vector3.Dot(Player.Camera.forward, delta.normalized) > .35f;

    private bool SeesPickup(Pickup pickup) => SeesPickup(pickup, out _);

    private bool SeesPickup(Pickup pickup, out Vector3 aim)
    {
        Vector3 eye = Player.Camera.position;
        aim = pickup.Position;
        var point = aim + Vector3.up * .06f;
        if (!InView(point - eye)) return false;
        if (!Physics.Linecast(eye, point, out var hit, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore))
        {
            if (pickup.Type is ItemType.MicroHID or ItemType.GunSCP127) aim = point;
            return true;
        }
        if (hit.collider.transform.IsChildOf(pickup.Base.transform))
        {
            aim = Vector3.MoveTowards(hit.point, eye, .01f);
            return true;
        }
        if (pickup.Type is not (ItemType.MicroHID or ItemType.GunSCP127) &&
            (area?.Room.Name != RoomName.Lcz914 || !Service.Refinement.Collecting(this) && pickup != extraOutput))
            return false;
        pickup.Base.GetComponentsInChildren(false, WeaponShapes);
        bool seen = false;
        foreach (var shape in WeaponShapes)
        {
            if (!shape.enabled || shape.isTrigger) continue;
            var bounds = shape.bounds;
            var end = bounds.extents.x > bounds.extents.z
                ? Vector3.right * bounds.extents.x * .7f : Vector3.forward * bounds.extents.z * .7f;
            if (SeeShape(shape, bounds.center, out aim) || SeeShape(shape, bounds.center + end, out aim) ||
                SeeShape(shape, bounds.center - end, out aim))
            {
                seen = true;
                break;
            }
        }
        WeaponShapes.Clear();
        return seen;

        bool SeeShape(Collider shape, Vector3 sample, out Vector3 surface)
        {
            surface = default;
            if (!shape.Raycast(new Ray(eye, sample - eye), out var contact, SightRange()) ||
                !InView(contact.point - eye)) return false;
            surface = Vector3.MoveTowards(contact.point, eye, .01f);
            return ClearLine(eye, surface);
        }
    }

    private void CancelSearch()
    {
        if (searching is { IsDestroyed: false } pickup) pickup.IsInUse = false;
        searching = null;
        search = null;
    }

    private bool SeesCabinet(LockerChamber chamber, Vector3 point)
    {
        var eye = Player.Camera.position;
        return InView(point - eye) && (!Physics.Linecast(eye, point, out var hit, FpcStateProcessor.Mask,
            QueryTriggerInteraction.Ignore) || hit.collider.transform.IsChildOf(chamber.Locker.Base.transform));
    }

    private void ObserveStorage(float now)
    {
        if (now < nextLockerScan) return;
        nextLockerScan = now + profile.Range(.25f, .42f);
        for (int i = spottedStorage.Count - 1; i >= 0; i--)
            if (now >= spottedStorage[i].Until) spottedStorage.RemoveAt(i);
        if (SightRange() <= 0 || area == null) return;
        Look(area);
        foreach (var edge in area.Exits)
            if (edge.Lift == null && edge.To.Storage.Count != 0 &&
                (edge.Entrance - Player.Position).sqrMagnitude <= 400f) Look(edge.To);

        void Look(FacilityMap.Area room)
        {
            foreach (var chamber in room.Storage)
            {
                if (!chamber.Base || (chamber.Base.transform.position - Player.Position).sqrMagnitude > 400f) continue;
                bool stand = chamber.Locker.Base is MicroStand;
                Vector3 point;
                if (stand) point = ShelfPosition(chamber);
                else if (InteractableCollider.TryGetCollider(chamber.Locker.Base, chamber.Id, out var handle))
                    point = ControlCenter(handle);
                else continue;
                if (!SeesCabinet(chamber, point) && (stand || !chamber.Base.Spawnpoint ||
                    !SeesCabinet(chamber, chamber.Base.Spawnpoint.position))) continue;
                for (int i = spottedStorage.Count - 1; i >= 0; i--)
                    if (spottedStorage[i].Chamber == chamber) { spottedStorage.RemoveAt(i); break; }
                if (stand && chamber.IsOpen) continue;
                spottedStorage.Add((chamber, point, now + (stand ? 5f : 2.5f), stand || chamber.IsOpen));
            }
        }
    }

    private bool CanOpenCabinet(LockerChamber chamber) => HasAccess(chamber.Base.PermissionsPolicy, chamber.Base);

    private bool IsWeaponDisplay(LockerChamber chamber) => area?.Room.Name == RoomName.Hcz127 &&
        chamber.Locker.Base.GetType() == typeof(MapGeneration.Distributors.Locker);

    private static Vector3 ShelfPosition(LockerChamber target) =>
        target.Base.Spawnpoint ? target.Base.Spawnpoint.position : target.Base.transform.position;

    private bool TryLocker(float now, bool passing = false)
    {
        if (Player.IsDisarmed || !Player.IsHuman || SightRange() <= 0 ||
            now < threatenUntil && Intent == Intent.Retreat) return false;
        if (now >= checkCompartmentsUntil || passing || visibleEnemy != null || now < threatenUntil ||
            evacuating || now < alertUntil || WarheadWarning || DecontaminationWarning)
            checkingLocker = null;
        if (openedShelf is { } shelf && now < inspectShelfUntil && (shelf - Player.Position).sqrMagnitude < 12f)
        {
            Set(Intent.Loot, null, quiet: true, aim: shelf);
            return true;
        }
        openedShelf = null;
        openedDisplay = false;
        if (passing && area?.Room.Name is RoomName.HczMicroHID or RoomName.Hcz127 &&
            TryLoot(now, false, displayOnly: true)) return true;
        if (storage == null || !storage.Base || now > lockerUntil)
        {
            if (storage != null && storage.Base && now > lockerUntil)
                skippedChambers[storage] = now + 30f;
            storage = null;
            float radiusSquared = passing ? 8f * 8f : 20f * 20f;
            float nearest = radiusSquared;
            for (int i = spottedStorage.Count - 1; i >= 0; i--)
            {
                var (chamber, point, expires, open) = spottedStorage[i];
                if (now >= expires || !chamber.Base || skippedChambers.TryGetValue(chamber, out var until) && now < until ||
                    passedCabinets.TryGetValue(chamber.Locker, out var skip) && now < skip) continue;
                float square = (point - Player.Position).sqrMagnitude;
                if (square > radiusSquared) continue;
                if (chamber.Locker == checkingLocker && square <= 9f) square *= .28f;
                if (chamber.Locker.Base is MicroStand || IsWeaponDisplay(chamber)) square *= .4f;
                if (square >= nearest || RecentlyFailed(point, now) || !open && !CanOpenCabinet(chamber)) continue;
                nearest = square;
                storage = chamber;
            }
            spottedStorage.Clear();
            if (storage != null)
            {
                if (storage.Locker.Base is MicroStand)
                {
                    if (WantsSupply(ItemType.MicroHID))
                    {
                        lockerUntil = now + (passing ? 2f : 4f);
                        return InspectMicroStand(storage, now);
                    }
                    passedCabinets[storage.Locker] = now + 30f;
                    storage = null;
                    return false;
                }
                bool display = IsWeaponDisplay(storage);
                bool armament = display || storage.Locker is RifleRackLocker or LargeLocker or ExperimentalWeaponLocker;
                var gun = armament ? FindGun() : null;
                bool lowAmmo = gun != null && gun.Type != ItemType.GunSCP127 && !AmmoAvailable(gun) && gun.StoredAmmo < 8;
                float chance = display
                    ? AgentEquipmentRules.DisplayInterest(profile.Curiosity, Preference(ItemType.GunSCP127),
                        gun == null || lowAmmo, passing)
                    : AgentEquipmentRules.CabinetInterest(profile.Curiosity, profile.Boldness, armament,
                        gun == null && (seeksWeapon || Soldier), lowAmmo, Player.IsInventoryFull, passing);
                if (armoryPlan == ArmoryPlan.Shelves && area?.CheckpointArmory != null)
                    chance = Mathf.Max(chance, Player.Role == RoleTypeId.FacilityGuard ? .92f : .78f);
                if (checkingLocker == storage.Locker) chance = Mathf.Max(chance, .96f);
                bool inspect = random.NextDouble() < chance;
                Journal?.Emit("npc.cabinet", new { cabinet = storage.Locker.Base.netId, slot = storage.Id,
                    armament, passing, inspect, chance }, Player.Position);
                if (!inspect)
                {
                    passedCabinets[storage.Locker] = now + profile.Range(8f, 22f);
                    storage = null;
                }
                else
                {
                    if (!passing && !display && checkingLocker != storage.Locker && storage.Locker is not RifleRackLocker &&
                        now >= forgetAt && now >= threatenUntil && now >= alertUntil && !evacuating &&
                        !WarheadWarning && !DecontaminationWarning && !Player.IsInventoryFull &&
                        random.NextDouble() < .18f + .44f * profile.Curiosity + (armament && gun == null ? .23f : 0f))
                    {
                        checkingLocker = storage.Locker;
                        checkCompartmentsUntil = now + profile.Range(4f, 8f);
                    }
                    lockerUntil = now + (passing ? 3f : 6f);
                    leaveAfter = Mathf.Max(leaveAfter, lockerUntil);
                }
            }
        }
        if (storage is not { } target) return !passing && TryCandyBowl(now);
        if (target.Locker.Base is MicroStand) return InspectMicroStand(target, now);
        if (!InteractableCollider.TryGetCollider(target.Locker.Base, target.Id, out var latch))
        { storage = null; return false; }
        Vector3 position = ControlCenter(latch);
        if (SeesCabinet(target, position))
        {
            if (target.IsOpen && (position - Player.Camera.position).sqrMagnitude <= 8f)
                return InspectShelf(target, now);
            if (!target.IsOpen && !CanOpenCabinet(target)) { storage = null; return false; }
        }
        if (!CanReach(latch))
        {
            if (FindControlStand(latch, now) is not { } stand)
            { skippedChambers[target] = now + 20f; storage = null; return false; }
            Set(Intent.Loot, stand, false, false, position);
            return true;
        }
        Set(Intent.Loot, null, quiet: true, aim: position);
        if (now >= useAfter && Vector3.Dot(Player.Camera.forward, (position - Player.Camera.position).normalized) > .84f)
        {
            if (!target.IsOpen)
            {
                if (!target.Base.CanInteract) return true;
                if (target.RequiredPermissions != 0 && !RoundParticipants.HasLockPicker(Player))
                {
                    var card = CardFor(target.Base.PermissionsPolicy, target.Base);
                    if (card == null) { storage = null; return false; }
                    if (!Equip(card, now)) return true;
                }
                if (!PressControl(latch)) return true;
                useAfter = now + (checkingLocker == target.Locker ? profile.Range(.35f, .62f) : .7f);
                if (target.IsOpen) return InspectShelf(target, now, opened: true);
            }
            else return InspectShelf(target, now);
        }
        return true;
    }

    private bool InspectMicroStand(LockerChamber target, float now)
    {
        var point = ShelfPosition(target);
        if ((point - Player.Position).sqrMagnitude <= 5.2f) return InspectShelf(target, now);
        Set(Intent.Loot, point, aim: point);
        return true;
    }

    private bool InspectShelf(LockerChamber target, float now, bool opened = false)
    {
        openedShelf = ShelfPosition(target);
        openedDisplay = target.Locker.Base is MicroStand || opened && IsWeaponDisplay(target);
        inspectShelfUntil = now + (openedDisplay ? profile.Range(1.8f, 2.4f) :
            checkingLocker == target.Locker ? profile.Range(.43f, .68f) : profile.Range(.86f, 1.32f));
        nextLootScan = now + (openedDisplay ? .12f : .26f);
        skippedChambers[target] = now + 25f;
        if (target.Locker is RifleRackLocker) passedCabinets[target.Locker] = now + 12f;
        storage = null;
        Set(Intent.Loot, null, quiet: true, aim: openedShelf);
        return true;
    }

    private void PickScpUpgrade()
    {
        if (!Player.IsSCP || !RoundParticipants.HasPerks || !Player.TryGetPerkInventory(out var inventory) ||
            inventory.UpgradeQueue.Upgrades.Count == 0) return;
        var choices = inventory.UpgradeQueue.Upgrades.Peek().Choices;
        if (choices.Length < 2)
        {
            if (choices.Length == 1) inventory.UpgradeQueue.Choose(0, out _);
            return;
        }

        float now = Time.realtimeSinceStartup;
        bool hurt = Player.Role != RoleTypeId.Scp079 && (now < threatenUntil ||
            Player.Health < Player.MaxHealth * .65f || Player.HumeShield < Player.MaxHumeShield * .35f);
        bool close = visibleEnemy is { IsDestroyed: false, IsAlive: true } enemy &&
            (enemy.Position - Player.Position).sqrMagnitude <= 25f && CanSeeTarget(enemy);
        bool zombies = Player.Role == RoleTypeId.Scp049 && Service.Scene.Any(p =>
            !p.IsDestroyed && p.Role == RoleTypeId.Scp0492 && (p.Position - Player.Position).sqrMagnitude < 625f && CanSeeTarget(p));
        bool lowPower = Player.RoleBase is Scp079Role pc && pc.SubroutineModule.TryGetSubroutine<Scp079AuxManager>(out var aux) &&
            aux.CurrentAux < aux.MaxAux * .3f;
        bool rushing = Player.RoleBase is Scp173Role statue &&
            statue.SubroutineModule.TryGetSubroutine<Scp173BreakneckSpeedsAbility>(out var speed) && speed.IsActive;

        int pick = 0;
        float total = 0f;
        for (int i = 0; i < choices.Length; i++)
        {
            var perk = choices[i].Perk;
            bool advancing = inventory.GetPerk(perk.Perk) != null;
            float value = perk.ID switch
            {
                "049.ArmyBuilder" => profile.Trust + (!zombies || ScpActionInProgress ? 2f : .5f),
                "049.Overlord" => zombies ? profile.SelfPreservation + (hurt ? 2f : .5f) : 0f,
                "079.Recharge" => profile.Curiosity + (lowPower ? 2f : .5f),
                "079.Efficiency" => profile.Trust + (now < watchAllyUntil ? 2f : 1f),
                "096.Pursuit" => profile.Boldness + (CanSwing096() && !close ? 2f : .5f),
                "096.Outburst" => profile.SelfPreservation + (advancing || !CanSwing096() ? 1f : .25f),
                "106.EndlessDecay" => profile.Boldness + (close ? 2f : .5f),
                "106.TeamPlayer" => (advancing ? profile.Trust : profile.SelfPreservation) + (hurt ? 2f : .5f),
                "173.Tank" => profile.SelfPreservation + (hurt || rushing && !advancing ? 2f : .5f),
                "173.Scouter" => profile.Curiosity + (advancing || ObservedStatue ? 1f : .5f),
                "939.Diseased" => profile.Boldness + (finishCloud > 0 || advancing && close ? 2f : .5f),
                "939.Speedster" => profile.Curiosity + (focusRequested || !close ? 1.5f : .5f),
                _ => 1f
            };
            float weight = Mathf.Lerp(1f, .15f + value, profile.Intelligence);
            total += weight;
            if (profile.Range(0, total) < weight) pick = i;
        }
        inventory.UpgradeQueue.Choose(pick, out _);
    }

    private bool CanSwing096() => Player.RoleBase is Scp096Role role && role.StateController.RageState == Scp096RageState.Enraged;

    private bool TransitThreat => evacuating || ridingLift || approachLocked && passage?.Lift != null;

    private bool EngageInTransit(float now, bool inCabin)
    {
        if (visibleEnemy is not { IsAlive: true } target ||
            (!inCabin && !TransitThreat && !(Player.IsHuman && Intent == Intent.Retreat && pursuit.Active(now) &&
                !crossing && !approachLocked && defensiveItem == 0 && LooksLikeScp(target) &&
                (target.Role != RoleTypeId.Scp096 || !Cries.Careful))) ||
            Player.IsDisarmed || RoundParticipants.IsCarrier(Player) || now < observationStart ||
            Player.Role == RoleTypeId.Scp096 && !CanSwing096()) return false;
        if (inCabin || !Player.IsSCP) return true;
        var offset = target.Position - Player.Position;
        float reach = 6f + profile.Boldness * 6f;
        return offset.sqrMagnitude <= reach * reach || Vector3.Dot(offset, steeringGoal - Player.Position) > 0;
    }

    private void Attack(float now, bool transit = false)
    {
        if (!transit && beamResponse.Withdrawing) return;
        var target = visibleEnemy;
        if (target == null || !(MayAttack(target) || OwesReply(target)) || now < observationStart || now < attackAfter ||
            Player.IsDisarmed || Player.GetEffect<Flashed>()?.IsEnabled == true || RoundParticipants.IsCarrier(Player)) return;
        Vector3 point = AttackPoint(target, AimPoint(target));
        Vector3 aim = (ObservedStatue ? StatueLandingAim(target) : point) - Player.Camera.position;
        float range = Vector3.Distance(point, Player.Camera.position);
        float aligned = Vector3.Dot(Player.Camera.forward, aim.normalized);
        if (aligned < .972f || ObservedStatue && !StatueAim.LinedUp(aligned, aim.sqrMagnitude) ||
            !CanSeeTarget(target)) return;
        if (!ClearLine(Player.Camera.position, point))
        {
            if (Player.IsHuman && area?.CheckpointWindow is { IsBroken: false } && aligned > .997f &&
                SightLine(Player.Camera.position, point)) FireGun(now, range, null);
            return;
        }

        if (RoundParticipants.IsHunter(Player))
        {
            if (range < 2.45f && Service.TryAttackSlot())
                StartMelee(Player.Items.FirstOrDefault(i => i.Type == ItemType.SCP1509), now, false);
            return;
        }
        if (Player.IsSCP)
        {
            if (Player.RoleBase is Scp3114Role skeleton && (!skeleton.SkeletonIdle ||
                !skeleton.SubroutineModule.TryGetSubroutine<Scp3114Slap>(out var slap) || !slap.Cooldown.IsReady ||
                skeleton.SubroutineModule.TryGetSubroutine<Scp3114Strangle>(out var grip) && grip.SyncTarget.HasValue)) return;
            bool rangedAbility = !transit && (Player.Role == RoleTypeId.Scp096 && range < 11f || ObservedStatue);
            if ((!rangedAbility && range >= 2.9f) || !Service.TryAttackSlot() ||
                !transit && TryCombatAbility(target, range, now)) return;
            if (range < 2.9f && ScpStrike(target))
            {
                attackAfter = now + profile.Range(.55f, .85f);
                Service.RecordFight();
                Journal?.Emit("npc.strike", new { range, aligned, ridingLift, evacuating }, point, target);
            }
            return;
        }
        if (transit && now >= nextTransitWeapon && swing == null && !grenadePrimed)
        {
            nextTransitWeapon = now + .35f;
            TrySpecialCombat(target, now, target.Position - Player.Position, false, transit: true);
        }
        if (!AttackWithEquipment(now, range, target, transit)) FireGun(now, range, target);
    }

    private void FireGun(float now, float range, Player? target)
    {
        if (grenadePrimed || swing != null || now < attackAfter || range > 45) return;
        bool reprisal = target != null && OwesReply(target);
        bool ordinary = target == null || reprisal || WantsCardRevenge(target) || CanHealByShot(Player, target);
        var gun = FindGun(range, LooksLikeScp(target), ordinary);
        if (gun == null || !Equip(gun, now) || Player.ReferenceHub.interCoordinator.AnyBlocker(BlockedInteraction.ItemPrimaryAction)) return;
        if (gun.Base.AnyModuleBusy() || gun.Base.TryGetModule<IReloaderModule>(out var reloader) && reloader.IsReloadingOrUnloading) return;
        if (target != null && !CanSeeTarget(target) || !SafeToFire(target, range, gun.Type)) return;
        if (!Service.TryAttackSlot()) return;
        if (gun.Base.TryGetModule<DisruptorActionModule>(out var disruptor))
        {
            if (disruptor.IsBusy || gun.StoredAmmo == 0) return;
            int before = gun.StoredAmmo;
            Command(disruptor.ServerProcessCmd, writer =>
            {
                writer.WriteByte(6);
                writer.WriteBool(range > 8f || LooksLikeScp(target) || gun.StoredAmmo == 1);
            });
            if (gun.StoredAmmo < before)
            {
                Service.RecordFight();
                Journal?.Emit("npc.shot", new { item = gun.Type.ToString(), gun.Serial, range, reprisal, ridingLift, evacuating }, lookGoal, target);
            }
            attackAfter = now + .4f;
            return;
        }
        bool automatic = gun.Base.TryGetModule<AutomaticActionModule>(out var action);
        bool shotgun = gun.Base.TryGetModule<PumpActionModule>(out var pump);
        if (automatic && gun.ChamberedAmmo == 0 && (!gun.OpenBolt || gun.StoredAmmo == 0) ||
            shotgun && !pump.IsLoaded || !automatic && !shotgun && gun.StoredAmmo == 0)
        {
            if (reloader != null && gun.CanReload && (AmmoAvailable(gun) || gun.Type == ItemType.GunSCP127 && gun.StoredAmmo > 0))
                gun.Reload();
            else if (gun.StoredAmmo > 0 && automatic) action.ServerCycleAction();
            else if (gun.StoredAmmo > 0 && shotgun) pump.Pump();
            attackAfter = now + .45f;
            return;
        }
        ReturningFire = reprisal || target != null && WantsCardRevenge(target);
        try
        {
            int before = gun.StoredAmmo + (shotgun ? pump.AmmoStored : gun.ChamberedAmmo);
            if (automatic)
            {
                Command(action.ServerProcessCmd, writer =>
                {
                    writer.WriteByte(0);
                    writer.WriteByte((byte)Mathf.Max(0, gun.StoredAmmo - action.ChamberSize));
                    writer.WriteByte(0);
                    WriteShot(writer);
                });
                ProcessAutomatic(action);
            }
            else if (shotgun)
            {
                Command(pump.ServerProcessCmd, WriteShot);
                ProcessPump(pump);
            }
            else if (gun.Base.TryGetModule<DoubleActionModule>(out var revolver))
            {
                Command(revolver.ServerProcessCmd, writer =>
                {
                    writer.WriteByte(6);
                    WriteShot(writer);
                });
                attackAfter = now + .35f;
            }
            else return;
            if (Player.CurrentItem == gun && gun.StoredAmmo + (shotgun ? pump.AmmoStored : gun.ChamberedAmmo) >= before)
            {
                attackAfter = now + .32f;
                return;
            }
            if (reprisal) SpendReply(target!);
        }
        finally { ReturningFire = false; }
        Service.RecordFight();
        Journal?.Emit("npc.shot", new { item = gun.Type.ToString(), gun.Serial, range, reprisal, burst, ridingLift, evacuating }, lookGoal, target);
        if (burst <= 0) burst = random.Next(2, range < 9 ? 7 : 5);
        float rate = gun.Firerate > 20f ? 60f / gun.Firerate : 1f / Mathf.Max(1f, gun.Firerate);
        attackAfter = Mathf.Max(attackAfter, now + Mathf.Max(rate, --burst > 0 ? profile.Range(.09f, .16f) : profile.Range(.28f, .65f)));
    }

    private void WriteShot(NetworkWriter writer)
    {
        var position = new RelativePosition(Player.Position);
        writer.WriteRelativePosition(position);
        writer.WriteQuaternion(WaypointBase.GetRelativeRotation(position.WaypointId, Player.Camera.rotation));
        writer.WriteReferenceHub(null!);
        writer.WriteRelativePosition(default);
    }

    private bool ScpStrike(Player target)
    {
        switch (Player.RoleBase)
        {
            case Scp049Role doctor when doctor.SubroutineModule.TryGetSubroutine<Scp049AttackAbility>(out var touch):
                Command(touch.ServerProcessCmd, w => w.WriteReferenceHub(target.ReferenceHub));
                return true;
            case Scp106Role oldMan when oldMan.SubroutineModule.TryGetSubroutine<Scp106Attack>(out var grab):
                Command(grab.ServerProcessCmd, w =>
                {
                    w.WriteReferenceHub(target.ReferenceHub);
                    w.WriteRelativePosition(new RelativePosition(target.Position));
                    w.WriteQuaternion(Player.Camera.rotation);
                    w.WriteRelativePosition(new RelativePosition(Player.Position));
                });
                return true;
            case Scp173Role statue when statue.SubroutineModule.TryGetSubroutine<Scp173SnapAbility>(out var snap) &&
                !snap.IsSpeeding && statue.SubroutineModule.TryGetSubroutine<Scp173ObserversTracker>(out var watchers) &&
                !watchers.IsObserved && AimStatueSnap(target):
                Command(snap.ServerProcessCmd, w =>
                {
                    w.WriteReferenceHub(target.ReferenceHub);
                    w.WriteRelativePosition(new RelativePosition(target.Position));
                    w.WriteRelativePosition(new RelativePosition(Player.Position));
                    w.WriteLowPrecisionQuaternion(new LowPrecisionQuaternion(Player.Camera.rotation));
                });
                return true;
            case Scp939Role dog when dog.SubroutineModule.TryGetSubroutine<Scp939ClawAbility>(out var claw):
                Strike(claw, target, true);
                return true;
            case Scp3114Role skeleton when skeleton.SubroutineModule.TryGetSubroutine<Scp3114Slap>(out var slap):
                Strike(slap, target, true);
                return true;
            case ZombieRole zombie when zombie.SubroutineModule.TryGetSubroutine<ZombieAttackAbility>(out var swipe):
                Strike(swipe, target, true);
                return true;
            case Scp1507Role bird when bird.SubroutineModule.TryGetSubroutine<Scp1507AttackAbility>(out var peck):
                Strike(peck, target, true);
                return true;
            case Scp096Role shy when CanSwing096() && shy.StateController.AbilityState == Scp096AbilityState.None &&
                shy.SubroutineModule.TryGetSubroutine<Scp096AttackAbility>(out var rage):
                Strike(rage, target, false);
                return true;
            default:
                return false;
        }
    }

    private void Strike(SubroutineBase ability, Player target, bool compressed)
    {
        Command(ability.ServerProcessCmd, w =>
        {
            w.WriteRelativePosition(new RelativePosition(Player.Position));
            if (compressed) w.WriteLowPrecisionQuaternion(new LowPrecisionQuaternion(Player.Camera.rotation));
            else w.WriteQuaternion(Player.Camera.rotation);
            w.WriteReferenceHub(target.ReferenceHub);
            w.WriteRelativePosition(new RelativePosition(target.Position));
        });
    }

    private void TryFlash(Player target, float now)
    {
        if (grenadePrimed || now < flashAfter || (Player.Position - target.Position).sqrMagnitude > 85) return;
        var item = Player.Items.FirstOrDefault(i => i.Type == ItemType.GrenadeFlash);
        if (item?.Base is not NativeThrowable flash || !Equip(item, now)) return;
        Prime(flash);
        grenadePrimed = flash.ThrowStopwatch.IsRunning;
        flashTarget = AimPoint(target) + Vector3.up;
        flashAfter = now + .52f;
    }

    private void FinishFlash(float now)
    {
        if (!grenadePrimed || now < flashAfter) return;
        if (Player.CurrentItem?.Base is NativeThrowable flash)
        {
            if (!ReadyToRelease(flash) && flash.ThrowStopwatch.IsRunning) return;
            if (flash.ItemTypeId == ItemType.GrenadeFlash && RoundParticipants.Mode == "hideandseek")
                Release(flash, false, Player.Camera.position, Player.Camera.rotation, Vector3.zero);
            else if (SafeGrenadeThrow(flash.ItemTypeId)) Release(flash, true, Player.Camera.position, Player.Camera.rotation, Vector3.zero);
            else CancelThrow(flash);
        }
        grenadePrimed = false;
        flashAfter = now + 2.5f;
    }

    private void SupportCamera()
    {
        if (Player.RoleBase is not Scp079Role role ||
            !role.SubroutineModule.TryGetSubroutine<Scp079CurrentCameraSync>(out var sync) ||
            !sync.TryGetCurrentCamera(out var eye) || !eye || !eye.CameraAnchor ||
            role.SubroutineModule.TryGetSubroutine<Scp079LostSignalHandler>(out var signal) && signal.Lost) return;

        float now = Time.realtimeSinceStartup;
        if (AnswerDoorRequest(role, sync, eye, now)) return;
        var room = Service.Map.At(eye.CameraPosition);
        if (room == null) return;
        ConfigureScanner(role, room.Room.Zone);
        var forward = eye.CameraAnchor.forward;
        bool WithCamera(Vector3 point)
        {
            var delta = point - eye.CameraPosition;
            return delta.sqrMagnitude < 900f && Vector3.Dot(delta.normalized, forward) > .5f &&
                ClearLine(eye.CameraPosition, point);
        }

        Scp079Camera? destination = null;
        float priority = float.NegativeInfinity;
        bool supporting = false;
        bool allyInZone = false;
        int contacts = 0;
        Player? hostile = null;
        float nearest = float.PositiveInfinity;
        foreach (var other in Service.Scene)
        {
            if (other == Player || other.IsDestroyed || !other.IsAlive || other.Role == RoleTypeId.Scp079) continue;
            if (other.IsSCP)
            {
                if (Submerged(other) || other.Room?.Base is not { } marker) continue;
                if (marker.Zone == room.Room.Zone) allyInZone = true;
                if (marker == room.Room) supporting = true;
                if (!Scp079Camera.TryGetMainCamera(marker, out var camera)) continue;
                if (now < watchAllyUntil && other == watchedAlly)
                {
                    destination = camera;
                    priority = float.PositiveInfinity;
                    continue;
                }
                float score = profile.Range(0, 1) - .025f * sync.GetSwitchCost(camera);
                if (score > priority) (destination, priority) = (camera, score);
                continue;
            }
            if (!Enemies(Player, other) || !CanNotice(other, eye.CameraPosition, forward, 30f)) continue;
            float square = (other.Position - eye.CameraPosition).sqrMagnitude;
            ++contacts;
            if (square < nearest) (hostile, nearest) = (other, square);
        }
        if (hostile == null)
        {
            if (!float.IsPositiveInfinity(priority) &&
                (destination == null || destination == eye || random.NextDouble() < profile.Curiosity * .24f))
            {
                int count = 0;
                foreach (var edge in room.Exits)
                    if (Scp079Camera.TryGetMainCamera(edge.To.Room, out var other) && other != eye &&
                        random.Next(++count) == 0) destination = other;
            }
            if (destination != null && destination != eye) SwitchCamera(sync, destination);
            return;
        }

        if (now >= nextComputerPing && allyInZone &&
            (!supporting || room.Exits.Any(e => e.Lift == null && e.Door != null && !e.Door.TargetState && !DoorIsBroken(e.Door)) ||
                room.InternalDoors.Exists(d => d && !d.TargetState && !DoorIsBroken(d))) &&
            role.SubroutineModule.TryGetSubroutine<Scp079PingAbility>(out var ping) && ping.IsReady)
        {
            nextComputerPing = now + profile.Range(4f, 7f);
            UseAbility(ping, w =>
            {
                w.WriteByte((byte)Scp079PingType.Human);
                w.WriteRelativePosition(new RelativePosition(hostile.Position));
                w.WriteVector3(Vector3.up);
            });
        }
        if (hostile.Room?.Base != room.Room) return;
        if (!RoundParticipants.BlackoutActive &&
            role.SubroutineModule.TryGetSubroutine<Scp079TeslaAbility>(out var tesla) && tesla.IsReady &&
            TeslaGate.AllGates.Any(gate => (gate.transform.position - hostile.Position).sqrMagnitude < 22f &&
                WithCamera(gate.transform.position + Vector3.up) &&
                !Service.Scene.Any(ally => !ally.IsDestroyed && ally != Player && ally.IsSCP && ally.IsAlive &&
                    (ally.Position - gate.transform.position).sqrMagnitude < 28f &&
                    CanNotice(ally, eye.CameraPosition, forward, 30f))))
        {
            UseAbility(tesla);
            return;
        }
        if (supporting && now >= keepOpenUntil && role.SubroutineModule.TryGetSubroutine<Scp079LockdownRoomAbility>(out var lockdown) &&
            lockdown.IsReady && hostile.RoleBase is IFpcRole fpc &&
            fpc.FpcModule.CurrentMovementState == PlayerMovementState.Sprinting)
        {
            UseAbility(lockdown);
            return;
        }
        if (supporting && RoundParticipants.Mode != "blackout")
        {
            if (contacts >= 4 && role.SubroutineModule.TryGetSubroutine<Scp079BlackoutZoneAbility>(out var zone) && zone.IsReady)
            {
                UseAbility(zone, w => w.WriteByte((byte)room.Room.Zone));
                return;
            }
            if (role.SubroutineModule.TryGetSubroutine<Scp079BlackoutRoomAbility>(out var dark) && dark.IsReady)
            {
                UseAbility(dark);
                return;
            }
        }
        if (!role.SubroutineModule.TryGetSubroutine<Scp079DoorStateChanger>(out var doors)) return;
        foreach (var edge in room.Exits)
        {
            if (edge.Door is not { } door || edge.Lift != null || DoorIsBroken(door) ||
                (hostile.Position - edge.Entrance).sqrMagnitude > 64 || !WithCamera(edge.Entrance + Vector3.up) ||
                now < keepOpenUntil && door == assistedDoor ||
                Service.Scene.Any(p => p != Player && !p.IsDestroyed && p.IsAlive && p.IsSCP &&
                    (p.Position - edge.Entrance).sqrMagnitude < 25f)) continue;
            if (door.TargetState)
            {
                UseAbility(doors, w => w.WriteUInt(door.netId));
                return;
            }
            if (door.ActiveLocks == 0 && role.SubroutineModule.TryGetSubroutine<Scp079DoorLockChanger>(out var locked))
            {
                UseAbility(locked, w => w.WriteUInt(door.netId));
                return;
            }
        }
    }

    private void ConfigureScanner(Scp079Role role, FacilityZone zone)
    {
        if (scannedZone == zone || zone == FacilityZone.Surface ||
            !role.SubroutineModule.TryGetSubroutine<Scp079TierManager>(out var tier) || tier.AccessTierLevel < 5 ||
            !role.SubroutineModule.TryGetSubroutine<Scp079ScannerZoneSelector>(out var zones) ||
            !role.SubroutineModule.TryGetSubroutine<Scp079ScannerTeamFilterSelector>(out var teams)) return;

        if (!scannedZone.HasValue)
        {
            bool[] groups = ScanTeams(teams).Select(team => team is Team.ClassD or Team.Scientists or
                Team.FoundationForces or Team.ChaosInsurgency).ToArray();
            UseAbility(teams, writer => Misc.WriteBoolArray(writer, groups));
        }
        bool[] selected = ((FacilityZone[])ScanZones.GetValue(null)).Select(candidate => candidate == zone).ToArray();
        if (!selected.Any(value => value)) return;
        UseAbility(zones, writer => Misc.WriteBoolArray(writer, selected));
        scannedZone = zone;
    }

    private static void Command(Action<NetworkReader> execute, Action<NetworkWriter> payload)
    {
        using var writer = NetworkWriterPool.Get();
        payload(writer);
        using var reader = NetworkReaderPool.Get(writer.ToArraySegment());
        execute(reader);
    }

    private bool TryResurrect(float now)
    {
        return Player.RoleBase is Scp049Role role &&
            role.SubroutineModule.TryGetSubroutine<Scp049ResurrectAbility>(out var ability) &&
            WorkOnBody(ability, now);
    }
}

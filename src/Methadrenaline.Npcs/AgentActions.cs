using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using CustomPlayerEffects;
using InventorySystem;
using Scp1509Item = InventorySystem.Items.Scp1509.Scp1509Item;
using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;
using InventorySystem.Items;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Firearms.Attachments;
using InventorySystem.Items.Scp1509;
using InventorySystem.Items.ToggleableLights;
using InventorySystem.Items.Usables;
using Interactables;
using InventorySystem.Searching;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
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
using NativeUsable = InventorySystem.Items.Usables.UsableItem;
using NativeThrowable = InventorySystem.Items.ThrowableProjectiles.ThrowableItem;

namespace Methadrenaline.Npcs;

internal static class UsefulLoot
{
    internal static ItemCategory Category(ItemType type) =>
        type.TryGetTemplate(out ItemBase template) && template != null ? template.Category : ItemCategory.None;

    internal static bool IsCard(ItemType type) => type == ItemType.SurfaceAccessPass || Category(type) == ItemCategory.Keycard;

    internal static bool IsUseful(ItemType type) => IsCard(type) || type is ItemType.MicroHID or ItemType.Medkit or ItemType.Painkillers
        or ItemType.SCP500 or ItemType.Adrenaline or ItemType.SCP207 or ItemType.SCP268 or ItemType.GrenadeHE or ItemType.GrenadeFlash or ItemType.Flashlight ||
        UsefulLoot.Category(type) is ItemCategory.Firearm or ItemCategory.Armor or ItemCategory.Ammo;
}

internal sealed partial class Agent
{
    private static readonly Dictionary<ushort, DoorPermissionFlags>? CustomCardPermissions =
        AccessTools.Field(typeof(InventorySystem.Items.Keycards.CustomPermsDetail), "CustomPermissions")?.GetValue(null)
        as Dictionary<ushort, DoorPermissionFlags>;
    private static readonly Action<AutomaticActionModule, ReferenceHub> AutomaticShot =
        AccessTools.MethodDelegate<Action<AutomaticActionModule, ReferenceHub>>(AccessTools.Method(typeof(AutomaticActionModule), "ServerShoot"));
    private static readonly Action<PumpActionModule, ReferenceHub> PumpShot =
        AccessTools.MethodDelegate<Action<PumpActionModule, ReferenceHub>>(AccessTools.Method(typeof(PumpActionModule), "ServerProcessShot"));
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
    private readonly Dictionary<LockerChamber, float> skippedChambers = new();
    private ISearchCompletor? search;
    private float finishSearch;
    private ushort equipped;
    private bool knifeRaised, grenadePrimed;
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
        turretAim = null;
        nextAim = 0;
        nextAid = aidUntil = splitUntil = 0;
        patient = null;
        ignoredLoot.Clear();
        skippedChambers.Clear();
        equipped = 0;
        knifeRaised = grenadePrimed = false;
        equipUntil = attackAfter = flashAfter = healUntil = lootUntil = 0;
        lockerUntil = nextLootScan = nextLockerScan = 0;
        nextAbility = nextObjectiveUse = finishCloud = finishDance = 0;
        panelRetryAt = refineAgainAt = 0;
        refinementCycles = 0;
        sawLever = sawPanel = returnToPanel = false;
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
        var gun = FindGun();
        if (bench == null)
        {
            nextTuning = now + profile.Range(12f, 26f);
            if (gun == null || gun.Serial == tunedSerial || random.NextDouble() > .35f + .5f * profile.Curiosity) return false;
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
        if (bench.Status == WorkstationController.WorkstationStatus.Offline && now >= useAfter)
        { bench.Interact(Player); useAfter = now + 1f; }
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
            if (now < equipUntil) return false;
            Player.CurrentItem = item;
            equipped = item.Serial;
            equipUntil = now + .33f;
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

    private bool HasAccess(DoorPermissionsPolicy permissions, IDoorPermissionRequester? requester = null)
    {
        if (permissions.RequiredPermissions == 0) return true;
        if (Player.IsSCP) return permissions.CheckPermissions(Player.ReferenceHub, requester, out _);
        if (!Player.IsDisarmed && (requester is DoorVariant door
                ? RoundParticipants.CanPickLock(Player, door)
                : requester == null && RoundParticipants.HasLockPicker(Player))) return true;
        return CardFor(permissions, requester) != null;
    }

    private bool HasBlockingLock(DoorVariant door) => door.ActiveLocks != 0 &&
        (Player.IsDisarmed || !RoundParticipants.CanPickLock(Player, door));

    private bool TryOpen(DoorVariant door, float now)
    {
        if (door.TargetState || DoorIsBroken(door) || CanPhaseDoor(door)) return true;
        if (HasBlockingLock(door)) return false;
        door = Service.Map.ReaderFor(door);
        if (door is Interactables.Interobjects.CheckpointDoor panel && (panel.CurSequence != 0 || panel.TargetState)) return true;
        if (HasBlockingLock(door)) return false;
        byte id = 0;
        if (InteractableCollider.AllInstances.TryGetValue(door, out var controls) && controls.Count > 0)
        {
            float distance = float.PositiveInfinity;
            foreach (var entry in controls)
            {
                if (!CanReach(entry.Value)) continue;
                float square = (entry.Value.transform.position - Player.Camera.position).sqrMagnitude;
                if (square < distance) (id, distance) = (entry.Key, square);
            }
            if (float.IsPositiveInfinity(distance)) return false;
        }
        else if ((door.transform.position - Player.Position).sqrMagnitude > 6.25f ||
            !ClearLine(Player.Camera.position, door.transform.position + Vector3.up)) return false;
        var permissions = door.PermissionsPolicy;
        if (permissions.RequiredPermissions != 0 && Player.IsHuman &&
            (Player.IsDisarmed || !RoundParticipants.CanPickLock(Player, door)))
        {
            var card = CardFor(permissions, door);
            if (card == null || !Equip(card, now)) return false;
        }
        door.ServerInteract(Player.ReferenceHub, id);
        if (door.TargetState) { Service.RecordDoorOpened(); TrackOpenedDoor(door, now); }
        return door.TargetState;
    }

    private FirearmItem? FindGun()
    {
        FirearmItem? fallback = null;
        ushort special = ActivePerk<NaughtyHunter>(Player)?.CurrentGun ?? 0;
        foreach (var item in Player.Items)
            if (item is FirearmItem fire && (fire.ChamberedAmmo > 0 || fire.StoredAmmo > 0 || Player.GetAmmo(fire.AmmoType) > 0) &&
                (fire.Base.TryGetModule<AutomaticActionModule>(out _) || fire.Base.TryGetModule<PumpActionModule>(out _)))
            {
                if (special == 0 || special == fire.Serial) return fire;
                fallback ??= fire;
            }
        return fallback;
    }

    private bool TryHeal(float now)
    {
        if (now < healUntil) { Set(Intent.Wait, null, quiet: true); return true; }
        if (Player.IsDisarmed || threatenUntil > now) return false;
        if (Player.Health <= Player.MaxHealth * .68f && TryUseAid(now)) return true;
        return RoundParticipants.HasPerks && TryPerkAid(now);
    }

    private bool TryUseAid(float now)
    {
        if (ActivePerk<Vampire>(Player) != null) return false;
        var aid = Player.Items.FirstOrDefault(i => i.Type is ItemType.Medkit or ItemType.Painkillers or ItemType.SCP500 or ItemType.Adrenaline);
        if (aid?.Base is not NativeUsable usable || !usable.CanStartUsing || usable.RemainingCooldown > 0) return TryCandy(now);
        Set(Intent.Wait, null, quiet: true);
        if (Equip(aid, now))
        {
            UsableItemsController.ServerEmulateMessage(aid.Serial, StatusMessage.StatusType.Start);
            healUntil = now + usable.UseTime + .2f;
        }
        return true;
    }

    private void UseFlashlight(float now)
    {
        if (passage is { Door: { TargetState: false } } edge && (edge.Entrance - Player.Position).sqrMagnitude < 9f) return;
        var item = Player.Items.FirstOrDefault(i => i.Type == ItemType.Flashlight);
        if (item?.Base is ToggleableLightItemBase { IsEmittingLight: false } && Equip(item, now))
            ToggleFlashlight(Player.ReferenceHub.connectionToClient, new FlashlightNetworkHandler.FlashlightMessage(item.Serial, true));
    }

    private float LootScore(Pickup pickup, bool needAccess)
    {
        var type = pickup.Type;
        if (RoundParticipants.Mode == "hideandseek")
            return type == ItemType.SCP268 && !Player.Items.Any(item => item.Type == type) ? 18f : 0f;
        if (RoundParticipants.IsSiteMap(type, pickup.Serial))
        {
            if (carriedMap != null || Player.IsInventoryFull || !SeesPickup(pickup)) return 0;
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
            if ((flags & DoorPermissionFlags.ExitGates) != 0) value += 18f;
            if ((flags & DoorPermissionFlags.Checkpoints) != 0) value += 11f;
            return needAccess ? value : value * .38f;
        }
        if (type == ItemType.MicroHID)
            return seeksWeapon && !Player.Items.Any(item => item.Type == type) ? 35f : 0f;
        if (type == ItemType.GrenadeHE)
            return ActivePerk<Rocketeer>(Player) != null && !Player.Items.Any(item => item.Type == type) ? 15f : 0;
        if (UsefulLoot.Category(type) == ItemCategory.Firearm) return FindGun() == null ? seeksWeapon ? 24f : 10f : 0f;
        if (UsefulLoot.Category(type) == ItemCategory.Ammo) return FindGun() != null && Player.GetAmmo(type) < 30 ? 8f : 0;
        if (type is ItemType.Medkit or ItemType.SCP500 or ItemType.Adrenaline or ItemType.Painkillers)
        {
            if (ActivePerk<Vampire>(Player) != null || Player.Items.Any(i => i.Type == type)) return 0f;
            if (ActivePerk<Mitosis>(Player) != null) return 14f;
            return type is ItemType.Medkit or ItemType.SCP500 ? 8f : 0f;
        }
        if (type == ItemType.Flashlight && RoundParticipants.BlackoutActive)
            return Player.Items.Any(i => i.Type == type) ? 0f : 14f;
        if (type == ItemType.Coin && RoundParticipants.HasPerks && PerkSpawner.PerkPickups.TryGetValue(pickup.Serial, out var perk))
            return PerkScore(pickup.Serial, perk);
        return 0;
    }

    private bool TryLoot(float now, bool needAccess, bool allowAlternative = true)
    {
        if (Player.IsDisarmed) { CancelSearch(); return false; }
        if (supplies != null && (supplies.IsDestroyed || !supplies.IsSpawned ||
            now > lootUntil || !Service.Refinement.AllowsLoot(this, supplies)))
        {
            if (!supplies.IsDestroyed && now > lootUntil) ignoredLoot[supplies.Serial] = now + 15f;
            CancelSearch();
            supplies = null;
        }
        if (supplies == null)
        {
            if (!allowAlternative || now < nextLootScan) return false;
            nextLootScan = now + profile.Range(.32f, .52f);
            float best = 1.5f;

            foreach (var pickup in area!.Loot)
            {
                if (pickup.IsDestroyed || pickup.IsInUse || pickup.IsLocked || !Service.Refinement.AllowsLoot(this, pickup) ||
                    ignoredLoot.TryGetValue(pickup.Serial, out float retry) && retry > now) continue;
                float square = (pickup.Position - Player.Position).sqrMagnitude;
                bool accessCard = needAccess && UsefulLoot.IsCard(pickup.Type);
                if (square > (accessCard ? 38f * 38f : 16f * 16f) ||
                    accessCard && Mathf.Abs(pickup.Position.y - Player.Position.y) > 4f) continue;
                bool coin = pickup.Type == ItemType.Coin;
                if (coin && !SeesPickup(pickup)) continue;
                float value = LootScore(pickup, needAccess) - Mathf.Sqrt(square) * .63f;
                if (value <= best) continue;
                if (coin || SeesPickup(pickup))
                {
                    best = value;
                    supplies = pickup;
                    lastSeenSupply = pickup.Position;
                }
            }
            lootUntil = now + 9f;
        }
        if (supplies is not { IsDestroyed: false } target) return false;
        bool visible = SeesPickup(target);
        if (visible) lastSeenSupply = target.Position;
        Vector3 position = lastSeenSupply;
        if (!visible && (Player.Position - position).sqrMagnitude < 2f)
        {
            supplies = null;
            CancelSearch();
            return false;
        }
        if (!visible || (Player.Position - position).sqrMagnitude > 5.2f)
        {
            CancelSearch();
            Set(Intent.Loot, position, false, false, position);
            return true;
        }

        Set(Intent.Loot, null, quiet: true, aim: position);
        if (target.Type == ItemType.Coin && (!RoundParticipants.HasPerks ||
            !PerkSpawner.PerkPickups.TryGetValue(target.Serial, out var offered) || PerkScore(target.Serial, offered) <= 0))
        {
            CancelSearch();
            supplies = null;
            return false;
        }
        if (searching == null)
        {
            if (target.IsInUse) { supplies = null; return false; }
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
            if (search!.ValidateUpdate()) search.Complete();
            CancelSearch();
            ignoredLoot[serial] = now + 10f;
            supplies = null;
        }
        return true;
    }

    private bool InView(Vector3 delta) =>
        delta.sqrMagnitude <= SightRange() * SightRange() &&
        Vector3.Dot(Player.Camera.forward, delta.normalized) > .35f;

    private bool SeesPickup(Pickup pickup)
    {
        Vector3 eye = Player.Camera.position;
        Vector3 point = pickup.Position + Vector3.up * .06f;
        return InView(point - eye) && (!Physics.Linecast(eye, point, out var hit,
            FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) || hit.collider.transform.IsChildOf(pickup.Base.transform));
    }

    private void CancelSearch()
    {
        if (searching is { IsDestroyed: false } pickup) pickup.IsInUse = false;
        searching = null;
        search = null;
    }

    private bool TryLocker(float now)
    {
        if (Player.IsDisarmed || !Player.IsHuman || now < threatenUntil && Intent == Intent.Retreat) return false;
        if (storage == null || !storage.Base || storage.IsOpen || now > lockerUntil)
        {
            if (storage != null && storage.Base && !storage.IsOpen && now > lockerUntil)
                skippedChambers[storage] = now + 30f;
            storage = null;
            if (now < nextLockerScan) return false;
            nextLockerScan = now + profile.Range(.55f, .85f);
            float nearest = 14f * 14f;
            foreach (var chamber in area!.Storage)
            {
                if (!chamber.Base || chamber.IsOpen || skippedChambers.TryGetValue(chamber, out var until) && now < until) continue;
                if (!InteractableCollider.TryGetCollider(chamber.Locker.Base, chamber.Id, out var handle)) continue;
                Vector3 point = handle.transform.position;
                float square = (point - Player.Position).sqrMagnitude;
                var policy = new DoorPermissionsPolicy(chamber.RequiredPermissions, true, false);
                if (square >= nearest || RecentlyFailed(point, now) || !HasAccess(policy) || !InView(point - Player.Camera.position)) continue;
                if (Physics.Linecast(Player.Camera.position, point, out var hit, FpcStateProcessor.Mask,
                    QueryTriggerInteraction.Ignore) && !hit.collider.transform.IsChildOf(chamber.Locker.Base.transform)) continue;
                nearest = square;
                storage = chamber;
            }
            lockerUntil = now + 6f;
        }
        if (storage is not { } target) return false;
        if (!InteractableCollider.TryGetCollider(target.Locker.Base, target.Id, out var latch))
        { storage = null; return false; }
        Vector3 position = latch.transform.position;
        if (!CanReach(latch))
        {
            if (FindControlStand(latch, now) is not { } stand)
            { skippedChambers[target] = now + 20f; storage = null; return false; }
            Set(Intent.Loot, stand, false, false, position);
            return true;
        }
        Set(Intent.Loot, null, quiet: true, aim: position);
        if (now >= useAfter)
        {
            var card = CardFor(new DoorPermissionsPolicy(target.RequiredPermissions, true, false), null);
            if (target.RequiredPermissions != 0 && !RoundParticipants.HasLockPicker(Player) &&
                (card == null || !Equip(card, now))) return true;
            target.Locker.Base.ServerInteract(Player.ReferenceHub, target.Id);
            useAfter = now + .7f;
        }
        return true;
    }

    private void PickScpUpgrade()
    {
        if (!Player.IsSCP || !RoundParticipants.HasPerks || !Player.TryGetPerkInventory(out var inventory) ||
            inventory.UpgradeQueue.Upgrades.Count == 0) return;
        var choices = inventory.UpgradeQueue.Upgrades.Peek().Choices;
        if (choices.Length != 0) inventory.UpgradeQueue.Choose(random.Next(choices.Length), out _);
    }

    private bool CanSwing096() => Player.RoleBase is Scp096Role role && role.StateController.RageState == Scp096RageState.Enraged;

    private void Attack(float now)
    {
        var target = visibleEnemy;
        if (target == null || !(MayAttack(target) || OwesReply(target)) || now < observationStart || now < attackAfter ||
            Player.IsDisarmed || Player.GetEffect<Flashed>()?.IsEnabled == true || RoundParticipants.IsCarrier(Player)) return;
        Vector3 point = AimPoint(target);
        Vector3 aim = point - Player.Camera.position;
        float range = aim.magnitude;
        float aligned = Vector3.Dot(Player.Camera.forward, aim.normalized);
        if (aligned < .972f || !ClearLine(Player.Camera.position, point)) return;

        if (RoundParticipants.IsHunter(Player))
        {
            if (range < 2.45f && Service.TryAttackSlot()) Knife(target, now);
            return;
        }
        if (Player.IsSCP)
        {
            bool rangedAbility = Player.Role is RoleTypeId.Scp096 or RoleTypeId.Scp173 && range < 11f;
            if ((!rangedAbility && range >= 2.9f) || !Service.TryAttackSlot() || TryCombatAbility(target, range, now)) return;
            if (range < 2.9f && ScpStrike(target))
            {
                attackAfter = now + profile.Range(.55f, .85f);
                Service.RecordFight();
            }
            return;
        }
        FireGun(now, range, target);
    }

    private void FireGun(float now, float range, Player? target)
    {
        var gun = FindGun();
        if (grenadePrimed || now < attackAfter || gun == null || range > 45 || !Equip(gun, now)) return;
        if (gun.IsReloadingOrUnloading || Player.ReferenceHub.interCoordinator.AnyBlocker(BlockedInteraction.ItemPrimaryAction)) return;
        if (!Service.TryAttackSlot()) return;
        if (gun.ChamberedAmmo == 0 && (!gun.OpenBolt || gun.StoredAmmo == 0))
        {
            if (gun.StoredAmmo > 0 && gun.Base.TryGetModule<AutomaticActionModule>(out var action)) action.ServerCycleAction();
            else gun.Reload();
            attackAfter = now + .45f;
            return;
        }
        var shooting = new PlayerShootingWeaponEventArgs(Player.ReferenceHub, gun.Base);
        PlayerEvents.OnShootingWeapon(shooting);
        if (!shooting.IsAllowed) { attackAfter = now + .4f; return; }
        bool reprisal = target != null && OwesReply(target);
        ReturningFire = reprisal || target != null && WantsCardRevenge(target);
        try
        {
            if (gun.Base.TryGetModule<AutomaticActionModule>(out var automatic)) AutomaticShot(automatic, Player.ReferenceHub);
            else if (gun.Base.TryGetModule<PumpActionModule>(out var pump)) PumpShot(pump, Player.ReferenceHub);
            else return;
            PlayerEvents.OnShotWeapon(new PlayerShotWeaponEventArgs(Player.ReferenceHub, gun.Base));
            if (reprisal) SpendReply(target!);
        }
        finally { ReturningFire = false; }
        Service.RecordFight();
        if (burst <= 0) burst = random.Next(2, range < 9 ? 7 : 5);
        float rate = gun.Firerate > 20f ? 60f / gun.Firerate : 1f / Mathf.Max(1f, gun.Firerate);
        attackAfter = now + Mathf.Max(rate, --burst > 0 ? profile.Range(.09f, .16f) : profile.Range(.28f, .65f));
    }

    private void Knife(Player target, float now)
    {
        if (Player.CurrentItem?.Base is not Scp1509Item knife)
        {
            var blade = Player.Items.FirstOrDefault(i => i.Type == ItemType.SCP1509);
            if (blade != null) Equip(blade, now);
            return;
        }
        if (!knifeRaised)
        {
            Command(knife.ServerProcessCmd, w => w.WriteByte((byte)Scp1509MessageType.AttackTriggered));
            knifeRaised = true;
            attackAfter = now + .22f;
            return;
        }
        knifeRaised = false;
        Command(knife.ServerProcessCmd, w =>
        {
            w.WriteByte((byte)Scp1509MessageType.AttackPerformed);
            w.WriteRelativePosition(new RelativePosition(Player.Position));
            w.WriteQuaternion(Player.Camera.rotation);
            w.WriteByte(1);
            w.WriteReferenceHub(target.ReferenceHub);
            w.WriteRelativePosition(new RelativePosition(target.Position));
        });
        Service.RecordFight();
        attackAfter = now + profile.Range(.68f, .83f);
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
            case Scp173Role statue when statue.SubroutineModule.TryGetSubroutine<Scp173SnapAbility>(out var snap):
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
            case Scp096Role shy when CanSwing096() && shy.SubroutineModule.TryGetSubroutine<Scp096AttackAbility>(out var rage):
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
        grenadePrimed = true;
        flashTarget = AimPoint(target) + Vector3.up;
        flashAfter = now + .52f;
    }

    private void FinishFlash(float now)
    {
        if (!grenadePrimed || now < flashAfter) return;
        if (Player.CurrentItem?.Base is NativeThrowable flash)
        {
            if (flash.ItemTypeId == ItemType.GrenadeHE)
            {
                if (!ReadyToRelease(flash) && flash.ThrowStopwatch.IsRunning) return;
                if (SafeGrenadeThrow()) Release(flash, true, Player.Camera.position, Player.Camera.rotation, Vector3.zero);
                else CancelThrow(flash);
            }
            else if (flash.ItemTypeId == ItemType.GrenadeFlash)
                Release(flash, false, Player.Camera.position, Player.Camera.rotation, Vector3.zero);
        }
        grenadePrimed = false;
        flashAfter = now + 2.5f;
    }

    private void SupportCamera()
    {
        if (Player.RoleBase is not Scp079Role role ||
            !role.SubroutineModule.TryGetSubroutine<Scp079CurrentCameraSync>(out var sync)) return;

        Scp079Camera? destination = null;
        float priority = float.NegativeInfinity;
        foreach (var ally in Service.Scene)
        {
            if (!ally.IsSCP || !ally.IsAlive || ally == Player || ally.Role == RoleTypeId.Scp079 ||
                ally.Room?.Base is not { } room || !Scp079Camera.TryGetMainCamera(room, out var camera)) continue;
            float score = sync.CurrentCamera == camera ? 2f : 0f;
            if (Service.Find(ally.ReferenceHub)?.visibleEnemy != null) score += 12f;
            if (score > priority) (destination, priority) = (camera, score);
        }
        if (destination != null && sync.CurrentCamera != destination)
        {
            Command(sync.ServerProcessCmd, w =>
            {
                w.WriteByte(0);
                w.WriteUShort(destination.SyncId);
            });
            Service.RecordAbility();
            return;
        }
        if (sync.CurrentCamera is not { } eye) return;
        var area = Service.Map.At(eye.CameraPosition);
        if (area == null || !role.SubroutineModule.TryGetSubroutine<Scp079DoorStateChanger>(out var doors)) return;
        ConfigureScanner(role, area.Room.Zone);

        foreach (var hostile in Service.Scene)
        {
            if (!Enemies(Player, hostile) || hostile.Room?.Base != area.Room ||
                !ClearLine(eye.CameraPosition, AimPoint(hostile))) continue;
            if (role.SubroutineModule.TryGetSubroutine<Scp079PingAbility>(out var ping) && ping.IsReady &&
                priority < 12f)
            {
                UseAbility(ping, w =>
                {
                    w.WriteByte((byte)Scp079PingType.Human);
                    w.WriteRelativePosition(new RelativePosition(hostile.Position));
                    w.WriteVector3(Vector3.up);
                });
            }
            if (RoundParticipants.Mode != "blackout" &&
                role.SubroutineModule.TryGetSubroutine<Scp079TeslaAbility>(out var tesla) && tesla.IsReady &&
                TeslaGate.AllGates.Any(gate => (gate.transform.position - hostile.Position).sqrMagnitude < 22f &&
                    !Service.Scene.Any(ally => ally.IsSCP && ally.IsAlive &&
                        (ally.Position - gate.transform.position).sqrMagnitude < 28f)))
            {
                UseAbility(tesla);
                return;
            }
            if (role.SubroutineModule.TryGetSubroutine<Scp079LockdownRoomAbility>(out var lockdown) &&
                lockdown.IsReady && priority >= 12f &&
                hostile.RoleBase is IFpcRole fpc && fpc.FpcModule.CurrentMovementState == PlayerMovementState.Sprinting)
            {
                UseAbility(lockdown);
                return;
            }
            if (RoundParticipants.Mode != "blackout" &&
                role.SubroutineModule.TryGetSubroutine<Scp079BlackoutZoneAbility>(out var zone) && zone.IsReady &&
                priority >= 12f && Service.Scene.Count(other => Enemies(Player, other) && other.Room?.Zone == area.Room.Zone) >= 4)
            {
                UseAbility(zone, w => w.WriteByte((byte)area.Room.Zone));
                return;
            }
            if (RoundParticipants.Mode != "blackout" &&
                role.SubroutineModule.TryGetSubroutine<Scp079BlackoutRoomAbility>(out var dark) && dark.IsReady &&
                priority >= 12f)
            {
                UseAbility(dark);
                return;
            }
            foreach (var edge in area.Exits)
            {
                if (edge.Door is not { } door || edge.Lift != null ||
                    (hostile.Position - edge.Entrance).sqrMagnitude > 64 ||
                    !ClearLine(eye.CameraPosition, edge.Entrance + Vector3.up)) continue;
                if (door.TargetState)
                {
                    UseAbility(doors, w => w.WriteUInt(door.netId));
                    return;
                }
                if (door.ActiveLocks == 0 &&
                    role.SubroutineModule.TryGetSubroutine<Scp079DoorLockChanger>(out var locked))
                {
                    UseAbility(locked, w => w.WriteUInt(door.netId));
                    return;
                }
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

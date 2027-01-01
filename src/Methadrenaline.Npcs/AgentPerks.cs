using System;
using System.Linq;
using HarmonyLib;
using Interactables;
using Interactables.Interobjects;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Usables.Scp330;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using Mirror;
using SwiftArcadeMode.Features;
using SwiftArcadeMode.Features.Humans.Perks.Content;
using UnityEngine;
using NativeThrowable = InventorySystem.Items.ThrowableProjectiles.ThrowableItem;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private PerkPreference? perkPreference;
    private Player? patient;
    private float nextAid, aidUntil, splitUntil;
    private LinearAdsModule? turretAim;
    private float nextAim, holdAimUntil;
    private float nextBowl;
    private Scp330Interobject? candyBowl;
    private static readonly Action<NetworkConnection, SelectScp330Message> UseCandy =
        AccessTools.MethodDelegate<Action<NetworkConnection, SelectScp330Message>>(
            AccessTools.Method(typeof(Scp330NetworkHandler), "ServerSelectMessageReceived"));
    private static readonly Func<NativeThrowable, bool> ReadyToRelease = AccessTools.MethodDelegate<Func<NativeThrowable, bool>>(
        AccessTools.PropertyGetter(typeof(NativeThrowable), "ReadyToThrow"));
    private static readonly Action<NativeThrowable> CancelThrow = AccessTools.MethodDelegate<Action<NativeThrowable>>(
        AccessTools.Method(typeof(NativeThrowable), "ServerProcessCancellation"));

    private static T? ActivePerk<T>(Player player) where T : PerkBase
    {
        if (RoundParticipants.HasPerks && PerkManager.Inventories.TryGetValue(player, out var inventory))
            foreach (var active in inventory.Perks)
                if (active is T perk) return perk;
        return null;
    }

    private float PerkScore(ushort serial, PerkAttribute perk)
    {
        if (Player.IsInventoryFull || !Player.IsHuman || PerkManager.HasRestrictions(Player, perk) ||
            !Player.TryGetPerkInventory(out var inventory)) return 0;
        var type = perk.Perk;
        if (type == typeof(FlashCoin) || type == typeof(Saiyan) ||
            type == typeof(SwiftArcadeMode.Features.Humans.Perks.Content.Gambler.Gambler)) return 0;
        if (type == typeof(Medic) && RoundParticipants.IsCouncilAgent(Player)) return 0;
        foreach (var active in inventory.Perks)
            if (active.GetType() == type) return 0;
        if (perk.HasConflicts(inventory, out _)) return 0;
        bool expands = type == typeof(PerkSlotUpgrade) || type == typeof(AdvancedPerkSlotUpgrade);
        int free = inventory.Limit - inventory.LimitUsage;
        bool useful = perk.ID == "LockPicker" || expands && free <= 1 ||
            (type == typeof(Regeneration) || type == typeof(SuperRegeneration)) &&
                Player.Health < Player.MaxHealth * .7f ||
            (type == typeof(Medic) || type == typeof(Turret) || type == typeof(Resupplier) ||
                type == typeof(FastHands) || type == typeof(MicroMissiles)) && FindGun(ordinaryOnly: true) != null ||
            type == typeof(Sharpshooter) && Player.Items.Any(item => item.Type == ItemType.GunRevolver) ||
            type == typeof(TrickOrTreater) && Player.Items.Any(item => item.Type == ItemType.SCP330) ||
            type == typeof(PizzaMan) && (Player.Health < Player.MaxHealth || profile.SelfPreservation > .55f) ||
            type == typeof(ArmoryKit) && ActivePerk<Rocketeer>(Player) != null ||
            (type == typeof(Rocketeer) || type == typeof(BombDuck)) &&
                (ActivePerk<ArmoryKit>(Player) != null || Player.Items.Any(item => item.Type == ItemType.GrenadeHE));
        var tier = perk.Rarity switch
        {
            Rarity.Secret => PerkTier.Secret,
            Rarity.Mythic => PerkTier.Mythic,
            Rarity.Legendary => PerkTier.Legendary,
            Rarity.Epic => PerkTier.Epic,
            Rarity.Rare => PerkTier.Rare,
            Rarity.Uncommon => PerkTier.Uncommon,
            _ => PerkTier.Common,
        };
        perkPreference ??= new PerkPreference(random, profile.Intelligence, profile.Curiosity);
        float score = perkPreference.Score(serial, tier, free, expands, useful);
        Journal?.Perk(serial, type.Name, tier, free, useful, score);
        return score;
    }

    private static bool CanHealByShot(Player shooter, Player other) =>
        shooter.Faction == other.Faction && ActivePerk<Medic>(shooter) != null;

    private bool TryCandyBowl(float now)
    {
        if (area?.Room.Name != MapGeneration.RoomName.Lcz330 || now < nextBowl || now < useAfter ||
            visibleEnemy != null || WarheadWarning || DecontaminationWarning ||
            !Scp330Bag.CanAddCandy(Player.ReferenceHub)) return false;
        if (!candyBowl) candyBowl = area.Room.GetComponentInChildren<Scp330Interobject>();
        if (!candyBowl || !InteractableCollider.AllInstances.TryGetValue(candyBowl!, out var controls))
        {
            nextBowl = now + 6f;
            return false;
        }
        foreach (var control in controls)
        {
            if (!control.Value) continue;
            var point = control.Value.transform.position;
            if (!CanInspect(Vector3.MoveTowards(point, Player.Camera.position, .15f), 5f)) continue;
            int taken = candyBowl!.PreviousUses.Count(use => use.LifeIdentifier == Player.LifeId);
            if (taken >= Scp330Interobject.MaxAmountPerLife ||
                Preference(ItemType.SCP330) > .35f + .55f * profile.Curiosity - .18f * taken)
            {
                nextBowl = now + 20f;
                return false;
            }
            if (!CanReach(control.Value))
            {
                if (FindControlStand(control.Value, now) is not { } stand) continue;
                Set(Intent.Loot, stand, aim: point);
                return true;
            }
            Set(Intent.Loot, null, quiet: true, aim: point);
            if (Vector3.Dot(Player.Camera.forward, (point - Player.Camera.position).normalized) > .87f)
            {
                if (!PressControl(control.Value)) return true;
                Journal?.Emit("npc.candy", new { takenBefore = taken }, point);
                nextBowl = now + Scp330Interobject.TakeCooldown + profile.Range(.2f, .8f);
            }
            return true;
        }
        nextBowl = now + .5f;
        return false;
    }

    private bool TryCandy(float now)
    {
        var item = Player.Items.FirstOrDefault(i => i.Type == ItemType.SCP330);
        if (item?.Base is not Scp330Bag bag || bag.IsUsing || bag.RemainingCooldown > 0) return false;
        int index = bag.Candies.FindIndex(kind => kind is CandyKindID.Red or CandyKindID.Green or
            CandyKindID.Purple or CandyKindID.Rainbow or CandyKindID.Blue);
        if (index < 0) return false;
        Set(Intent.Wait, null, quiet: true);
        if (!Equip(item, now)) return true;
        UseCandy(Player.ReferenceHub.connectionToClient, new SelectScp330Message { Serial = item.Serial, CandyID = index });
        if (!bag.IsUsing) return false;
        healUntil = now + bag.UseTime + .2f;
        return true;
    }

    private bool HoldFiringLine(Player target, float meters, float now)
    {
        if (!RoundParticipants.HasPerks || meters < (LooksLikeScp(target) ? 23f : 12f) || now < nextAim && turretAim == null ||
            crossing || approachLocked || ridingLift || WarheadWarning || DecontaminationWarning ||
            Player.CurrentItem is not FirearmItem gun || gun.IsReloadingOrUnloading ||
            ActivePerk<Turret>(Player) == null || !gun.Base.TryGetModule<LinearAdsModule>(out var module)) return false;
        if (turretAim == null)
        {
            nextAim = now + profile.Range(3f, 6f);
            if (random.NextDouble() > .35f + .5f * profile.Boldness) return false;
            Command(module.ServerProcessCmd, writer => writer.WriteBool(true));
            turretAim = module;
            holdAimUntil = now + profile.Range(1.3f, 2.4f);
        }
        Set(Intent.Fight, null, aim: AimPoint(target));
        return true;
    }

    private void LowerSights()
    {
        var module = turretAim;
        turretAim = null;
        if (module != null && Player.CurrentItem is FirearmItem gun &&
            gun.Base.TryGetModule<LinearAdsModule>(out var held) && held == module)
            Command(module.ServerProcessCmd, writer => writer.WriteBool(false));
    }

    private bool TryPerkAid(float now)
    {
        if (grenadePrimed || visibleEnemy != null || now < alertUntil || RoundParticipants.IsCouncilAgent(Player)) return false;
        if (now < splitUntil && Player.Health >= Player.MaxHealth && ActivePerk<Mitosis>(Player) != null)
            return TryUseAid(now);
        if (now >= nextAid)
        {
            nextAid = now + profile.Range(2f, 4f);
            patient = null;
            if (Player.Health >= Player.MaxHealth && ActivePerk<Mitosis>(Player) is { } split &&
                split.Spawned.Count < split.Limit && random.NextDouble() < .5 && TryUseAid(now))
            {
                if (now >= healUntil) splitUntil = now + .95f;
                return true;
            }
            if (ActivePerk<Medic>(Player) == null || ActivePerk<MicroMissiles>(Player) != null ||
                ActivePerk<NaughtyHunter>(Player) != null || ActivePerk<Furnace>(Player) != null ||
                FindGun(ordinaryOnly: true) == null || random.NextDouble() > .5 + .4 * profile.Intelligence) return false;
            float mostHurt = .85f;
            var eye = Player.Camera;
            foreach (var ally in Service.Scene)
            {
                if (ally == Player || ally.IsDestroyed || !ally.IsAlive || !ally.IsHuman || ally.Faction != Player.Faction ||
                    Enemies(Player, ally) || Distrust(ally) || !CanNotice(ally, eye.position, eye.forward, Mathf.Min(12f, SightRange())) ||
                    ally.Health >= ally.MaxHealth * mostHurt) continue;
                patient = ally;
                mostHurt = ally.Health / ally.MaxHealth;
            }
            aidUntil = now + 1.5f;
        }
        if (patient is not { IsDestroyed: false, IsAlive: true } target || now >= aidUntil ||
            !CanHealByShot(Player, target) || Enemies(Player, target) || Distrust(target) || target.Health >= target.MaxHealth ||
            !CanNotice(target, Player.Camera.position, Player.Camera.forward, Mathf.Min(12f, SightRange()))) return false;
        var aim = AimPoint(target);
        Set(Intent.Support, null, aim: aim);
        var delta = aim - Player.Camera.position;
        if (Vector3.Dot(Player.Camera.forward, delta.normalized) > .9995f)
            FireGun(now, delta.magnitude, target);
        return true;
    }

    private bool TryPerkGrenade(Player target, float now, Vector3 delta)
    {
        if (grenadePrimed) return true;
        if (now < flashAfter || delta.sqrMagnitude is < 81f or > 324f || Player.IsDisarmed ||
            ridingLift || crossing || approachLocked || OwesReply(target) || WantsCardRevenge(target) ||
            swing != null || !CanSeeTarget(target)) return false;
        bool rocket = ActivePerk<Rocketeer>(Player) != null;
        bool trained = rocket || ActivePerk<ArmoryKit>(Player) != null || ActivePerk<BombDuck>(Player) != null;
        Item? item = null;
        float best = 0f;
        foreach (var candidate in Player.Items)
        {
            if (candidate.Base is not NativeThrowable) continue;
            float score = candidate.Type switch
            {
                ItemType.GrenadeHE => trained ? 3f : 1f,
                ItemType.GrenadeFlash when !LooksLikeScp(target) => 1.2f,
                ItemType.SCP018 => LooksLikeScp(target) ? 1.35f : .8f,
                ItemType.SCP2176 when !LooksLikeScp(target) && !RoundParticipants.BlackoutActive => .85f,
                ItemType.Snowball or ItemType.Coal or ItemType.SpecialCoal => .4f,
                _ => 0
            };
            if (score <= 0f) continue;
            score += Preference(candidate.Type);
            if (score > best) (best, item) = (score, candidate);
        }
        if (item?.Base is not NativeThrowable grenade) return false;
        if (Player.CurrentItem != item && random.NextDouble() > AgentEquipmentRules.GrenadeChance(
            profile.Boldness, profile.SelfPreservation, delta.sqrMagnitude < 121f, trained, LooksLikeScp(target)))
        {
            flashAfter = now + profile.Range(2f, 4f);
            return false;
        }
        flashTarget = AimPoint(target) + Vector3.up * (rocket && item.Type == ItemType.GrenadeHE ? 0f : .65f);
        if (!ClearBlastArea(item.Type, false)) return false;
        Set(Intent.Support, null, aim: flashTarget);
        if (!Equip(item, now)) return Player.CurrentItem == item;
        Prime(grenade);
        grenadePrimed = grenade.ThrowStopwatch.IsRunning;
        flashAfter = now + (grenadePrimed ? .48f : 2f);
        return grenadePrimed;
    }

    private bool SafeGrenadeThrow(ItemType item) => visibleEnemy is { IsAlive: true } target && CanSeeTarget(target) && MayAttack(target) &&
        (target.Position - flashTarget).sqrMagnitude < 16f && (Player.Position - flashTarget).sqrMagnitude > 64f &&
        Vector3.Dot(Player.Camera.forward, (flashTarget - Player.Camera.position).normalized) > .99f && ClearBlastArea(item, true);

    private bool ClearBlastArea(ItemType item, bool releasing)
    {
        var eye = Player.Camera;
        var offset = flashTarget - eye.position;
        if (!ClearLine(eye.position, flashTarget) || !SafeToFire(visibleEnemy, offset.magnitude)) return false;
        var roll = Vector3.zero;
        if (item == ItemType.GrenadeHE && ActivePerk<Rocketeer>(Player) == null)
        {
            var direction = releasing ? eye.forward : offset.normalized;
            roll = Flat(direction).normalized * (19f + 2f * profile.SelfPreservation) - Flat(offset);
        }
        float lengthSquared = roll.sqrMagnitude;
        foreach (var other in Service.Scene)
        {
            if (other == Player || other.IsDestroyed || !other.IsAlive) continue;
            var delta = other.Position - flashTarget;
            if (lengthSquared > .01f) delta -= roll * Mathf.Clamp01(Vector3.Dot(delta, roll) / lengthSquared);
            if (delta.sqrMagnitude < 64f && CanSeeTarget(other) && ProtectFromCrossfire(other)) return false;
        }
        return true;
    }
}

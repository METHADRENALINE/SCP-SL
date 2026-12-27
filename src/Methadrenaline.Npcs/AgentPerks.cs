using System;
using System.Linq;
using HarmonyLib;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Usables.Scp330;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using Mirror;
using PlayerRoles;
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
            (type == typeof(Medic) || type == typeof(Turret)) && FindGun() != null ||
            type == typeof(ArmoryKit) && ActivePerk<Rocketeer>(Player) != null ||
            type == typeof(Rocketeer) && Player.Items.Any(item => item.Type == ItemType.GrenadeHE);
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
        return perkPreference.Score(serial, tier, free, expands, useful);
    }

    private static bool CanHealByShot(Player shooter, Player other) =>
        shooter.Faction == other.Faction && ActivePerk<Medic>(shooter) != null;

    private bool TryCandy(float now)
    {
        if (!RoundParticipants.HasPerks || ActivePerk<TrickOrTreater>(Player) == null) return false;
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
        if (!RoundParticipants.HasPerks || meters < (target.IsSCP ? 23f : 12f) || now < nextAim && turretAim == null ||
            crossing || approachLocked || ridingLift || AlphaWarheadController.InProgress ||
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
                split.Spawned.Count < split.Limit && random.NextDouble() < .5 &&
                Service.Scene.Any(p => !p.IsDestroyed && p.Role == RoleTypeId.Spectator) && TryUseAid(now))
            {
                if (now >= healUntil) splitUntil = now + .95f;
                return true;
            }
            if (ActivePerk<Medic>(Player) == null || ActivePerk<MicroMissiles>(Player) != null ||
                ActivePerk<NaughtyHunter>(Player) != null || ActivePerk<Furnace>(Player) != null ||
                FindGun() == null || random.NextDouble() > .5 + .4 * profile.Intelligence) return false;
            float mostHurt = .85f;
            var eye = Player.Camera;
            foreach (var ally in Service.Scene)
            {
                if (ally == Player || ally.IsDestroyed || !ally.IsAlive || !ally.IsHuman || ally.Faction != Player.Faction ||
                    Enemies(Player, ally) || ally.Health >= ally.MaxHealth * mostHurt ||
                    !CanNotice(ally, eye.position, eye.forward, Mathf.Min(12f, SightRange()))) continue;
                patient = ally;
                mostHurt = ally.Health / ally.MaxHealth;
            }
            aidUntil = now + 1.5f;
        }
        if (patient is not { IsDestroyed: false, IsAlive: true } target || now >= aidUntil ||
            !CanHealByShot(Player, target) || Enemies(Player, target) || target.Health >= target.MaxHealth ||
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
        if (!RoundParticipants.HasPerks || now < flashAfter || delta.sqrMagnitude is < 81f or > 324f ||
            Player.IsDisarmed || ridingLift || crossing || approachLocked || OwesReply(target)) return false;
        bool rocket = ActivePerk<Rocketeer>(Player) != null;
        if (!rocket && ActivePerk<ArmoryKit>(Player) == null) return false;
        var item = Player.Items.FirstOrDefault(i => i.Type == ItemType.GrenadeHE);
        if (item?.Base is not NativeThrowable grenade) return false;
        if (Player.CurrentItem != item && random.NextDouble() > .2 + .55 * profile.Boldness)
        {
            flashAfter = now + profile.Range(2f, 4f);
            return false;
        }
        flashTarget = AimPoint(target) + Vector3.up * (rocket ? 0f : .65f);
        if (!ClearBlastArea()) return false;
        Set(Intent.Support, null, aim: flashTarget);
        if (!Equip(item, now)) return true;
        Prime(grenade);
        grenadePrimed = grenade.ThrowStopwatch.IsRunning;
        flashAfter = now + (grenadePrimed ? .48f : 2f);
        return grenadePrimed;
    }

    private bool SafeGrenadeThrow() => visibleEnemy is { IsAlive: true } target && MayAttack(target) &&
        (target.Position - flashTarget).sqrMagnitude < 16f && (Player.Position - flashTarget).sqrMagnitude > 64f &&
        Vector3.Dot(Player.Camera.forward, (flashTarget - Player.Camera.position).normalized) > .99f && ClearBlastArea();

    private bool ClearBlastArea()
    {
        if (!ClearLine(Player.Camera.position, flashTarget)) return false;
        foreach (var other in Service.Scene)
            if (other != Player && !other.IsDestroyed && other.IsAlive &&
                (other.Position - flashTarget).sqrMagnitude < 64f && !Enemies(Player, other)) return false;
        return true;
    }
}

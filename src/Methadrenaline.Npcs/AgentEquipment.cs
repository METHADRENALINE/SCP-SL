using System;
using System.Collections.Generic;
using System.Linq;
using Interactables.Interobjects.DoorUtils;
using InventorySystem;
using InventorySystem.Configs;
using InventorySystem.Items.Firearms.Modules;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using PlayerRoles;
using SwiftArcadeMode.Features.Humans.Perks.Content;
using UnityEngine;
using Micro = InventorySystem.Items.MicroHID.MicroHIDItem;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly Dictionary<ItemType, float> favorites = new();
    private float nextPreparation, nextReload, nextCabinAid, nextCharge;
    private ushort preparing, fightingWith;

    private void ResetEquipment()
    {
        favorites.Clear();
        nextPreparation = nextReload = nextCabinAid = nextCharge = nextModeItem = nextTransitWeapon = 0f;
        preparing = fightingWith = defensiveItem = 0;
        recoveryItem = 0;
        readyWeaponAt = markerUntil = 0;
        lowWindup = false;
        recoveryHeading = default;
        bladeTarget = null;
        swing = null;
        chargingClub = false;
    }

    private float Preference(ItemType type)
    {
        if (!favorites.TryGetValue(type, out float value)) favorites[type] = value = profile.Range(0, 1);
        return value;
    }

    private static int ArmorRank(ItemType type) => type switch
    {
        ItemType.ArmorHeavy => 3,
        ItemType.ArmorCombat => 2,
        ItemType.ArmorLight => 1,
        _ => 0
    };

    private float Strength(ItemType type) => (type switch
    {
        ItemType.GunCOM15 => 5,
        ItemType.GunCOM18 or ItemType.GunRevolver => 7,
        ItemType.GunFSP9 or ItemType.GunCom45 => 9,
        ItemType.GunShotgun or ItemType.GunCrossvec or ItemType.GunA7 => 11,
        ItemType.GunSCP127 or ItemType.GunE11SR or ItemType.GunAK => 13,
        ItemType.GunFRMG0 or ItemType.GunLogicer => 14,
        ItemType.ParticleDisruptor => 12,
        _ => 0
    }) + Preference(type) * 4f;

    private bool AmmoAvailable(FirearmItem gun) =>
        gun.Type is not (ItemType.ParticleDisruptor or ItemType.GunSCP127) &&
        gun.AmmoType != ItemType.None && Player.GetAmmo(gun.AmmoType) > 0;

    private static bool RoundReady(FirearmItem gun)
    {
        if (gun.Base.TryGetModule<PumpActionModule>(out var pump)) return pump.IsLoaded || gun.StoredAmmo > 0;
        return gun.ChamberedAmmo > 0 || gun.StoredAmmo > 0;
    }

    private bool Exhausted(Item item) =>
        item.Base is Micro micro && (micro.BrokenSync.Broken || micro.EnergyManager.Energy <= 0f) ||
        item is FirearmItem gun && gun.Type != ItemType.GunSCP127 && !RoundReady(gun) && !AmmoAvailable(gun);

    private bool HasUsableItem(ItemType type) => Player.Items.Any(item => item.Type == type && !Exhausted(item));

    private FirearmItem? FindGun(float range = 15f, bool againstScp = false, bool ordinaryOnly = false)
    {
        FirearmItem? best = null;
        float bestScore = 0;
        ushort marked = ActivePerk<NaughtyHunter>(Player)?.CurrentGun ?? 0;
        foreach (var item in Player.Items)
        {
            if (item is not FirearmItem gun || ordinaryOnly && gun.Type == ItemType.ParticleDisruptor) continue;
            bool loaded = RoundReady(gun);
            if (gun.Serial == marked && (!loaded || ordinaryOnly)) continue;
            float preference = gun.Type == ItemType.ParticleDisruptor ? againstScp ? 10f : -7f : 0f;
            if (gun.Type == ItemType.GunRevolver && ActivePerk<Sharpshooter>(Player) != null)
                preference += (againstScp ? 10f : 3f) + 4f * profile.Intelligence;
            if (loaded && gun.Serial == marked && (againstScp || range < 10f))
                preference += 10f * profile.Intelligence;
            if (loaded && gun.MaxAmmo >= 20 && ActivePerk<MicroMissiles>(Player) != null)
                preference += (range > 10f ? 5f : -5f) * profile.Intelligence;
            float score = AgentEquipmentRules.GunScore(Strength(gun.Type), loaded, !loaded && AmmoAvailable(gun),
                gun.Type == ItemType.GunSCP127, gun == Player.CurrentItem, gun.Serial == marked, range < 9f,
                gun.Type is ItemType.GunShotgun or ItemType.GunCom45 or ItemType.GunFSP9, preference);
            if (score > bestScore) (best, bestScore) = (gun, score);
        }
        return best;
    }

    private bool HasSpecialWeapon() => Player.Items.Any(item => item.Type is ItemType.SCP1509 or ItemType.Jailbird or ItemType.MarshmallowItem ||
        item.Base is Micro micro && !micro.BrokenSync.Broken && micro.EnergyManager.Energy > 0f);

    private bool WantsSpecialWeapon(ItemType type)
    {
        if (type == ItemType.MicroHID)
        {
            bool escaping = Player.Role is RoleTypeId.ClassD or RoleTypeId.Scientist && Carries(DoorPermissionFlags.ExitGates);
            return Preference(type) < AgentEquipmentRules.MicroInterest(profile.Curiosity, profile.Boldness,
                profile.SelfPreservation, seeksWeapon, Player.Health < Player.MaxHealth * .5f, escaping);
        }
        float chance = .16f + .4f * profile.Curiosity + .35f * profile.Boldness + (seeksWeapon ? .15f : 0);
        float interest = Preference(type);
        return (type == ItemType.SCP1509 ? 1f - interest : interest) <= chance;
    }

    private float EquipmentInterest(Pickup pickup)
    {
        var type = pickup.Type;
        float interest = Preference(type);
        var category = UsefulLoot.Category(type);
        if (category == ItemCategory.Ammo)
        {
            if (!Player.Items.Any(item => item is FirearmItem gun && gun.AmmoType == type)) return 0f;
            int reserve = Player.GetAmmo(type);
            int limit = InventoryLimits.GetAmmoLimit(type, Player.ReferenceHub);
            return reserve < limit ? 6f + 9f * (1f - (float)reserve / limit) : 0;
        }
        if (type == ItemType.Medkit && ActivePerk<Vampire>(Player) == null &&
            (KnowsPizza(pickup.Serial) || pickup.Serial == offeredKit && Time.realtimeSinceStartup < offerUntil))
            return 12f + profile.Intelligence * 9f;
        if (HasUsableItem(type)) return 0;
        if (category == ItemCategory.Armor)
        {
            int rank = ArmorRank(type);
            if (Player.Items.Any(item => ArmorRank(item.Type) >= rank)) return 0;
            return 9f + rank * 2f + profile.SelfPreservation * 4f;
        }
        if (type is ItemType.MicroHID or ItemType.ParticleDisruptor or ItemType.Jailbird or ItemType.SCP1509)
        {
            if (!WantsSpecialWeapon(type)) return 0;
            return (type == ItemType.MicroHID ? 23f : 14f) + profile.Boldness * 9f + (FindGun() == null ? 6f : 0f);
        }
        if (category == ItemCategory.Firearm || type == ItemType.GunSCP127)
        {
            if (ActivePerk<Sharpshooter>(Player) != null)
                return HasUsableItem(ItemType.GunRevolver) ? 0f : 19f + 6f * profile.Intelligence;
            var current = FindGun();
            if (current == null) return seeksWeapon || Soldier ? 25f : 11f + 5f * profile.Boldness;
            float gain = Strength(type) - Strength(current.Type);
            if (type == ItemType.GunSCP127) gain += 2f + 3f * profile.Curiosity;
            if (!AmmoAvailable(current) && current.Type != ItemType.GunSCP127 && current.StoredAmmo < 5) gain += 4f;
            return gain > 1f ? 8f + gain : 0f;
        }
        if (type is ItemType.Medkit or ItemType.SCP500 or ItemType.Adrenaline or ItemType.Painkillers)
        {
            if (ActivePerk<Vampire>(Player) != null) return 0;
            float missing = 1f - Player.Health / Player.MaxHealth;
            return 7f + 15f * missing + profile.SelfPreservation * 3f + (type == ItemType.SCP500 ? 7f : 0f)
                + (ActivePerk<Mitosis>(Player) != null ? 5f : 0f);
        }
        if (type == ItemType.Radio)
            return UsesRadio && RoundParticipants.Mode == "plain" && !Player.IsInventoryFull &&
                interest < .18f + .56f * profile.Curiosity ? 5f + 3f * profile.Intelligence : 0f;
        if (type is ItemType.Lantern or ItemType.Flashlight)
            return RoundParticipants.BlackoutActive &&
                !Player.Items.Any(i => i.Type is ItemType.Lantern or ItemType.Flashlight) ? 17f : 0f;
        if (type == ItemType.GrenadeHE && ActivePerk<Rocketeer>(Player) != null) return 18f;
        if (type == ItemType.SCP2176 && interest < .52f + .29f * profile.Intelligence + .18f * profile.SelfPreservation)
            return 13f + profile.Curiosity * 5f;
        if (type == ItemType.SCP268)
            return interest < .7f - .4f * profile.SelfPreservation - .23f * profile.Curiosity ? 0f :
                10f + profile.SelfPreservation * 8f + interest * 4f;
        if (interest > .23f + .55f * profile.Curiosity + .17f * profile.Boldness) return 0;
        return type switch
        {
            ItemType.SCP330 => ActivePerk<TrickOrTreater>(Player) != null ? 17f : 10f + profile.SelfPreservation * 6f,
            ItemType.AntiSCP207 => 10f + profile.SelfPreservation * 8f,
            ItemType.SCP207 or ItemType.Scp021J => 11f + profile.Boldness * 5f,
            ItemType.SCP1344 when HasUsableItem(ItemType.MicroHID) => 16f + 5f * profile.Intelligence,
            ItemType.SCP1853 or ItemType.SCP1344 => FindGun() != null ? 14f : 6f,
            ItemType.SCP1507Tape when RoundParticipants.Mode is "plain" or "blackout" => 5f + profile.Curiosity * 6f,
            ItemType.SCP1576 when Service.Scene.Any(p => !p.IsDestroyed && !p.IsNpc && p.IsHuman &&
                p.Faction == Player.Faction && CanSeeTarget(p)) => 8f + profile.Curiosity * 4f,
            ItemType.GrenadeHE or ItemType.GrenadeFlash or ItemType.SCP018 => 7f + profile.Boldness * 8f,
            ItemType.SCP244a or ItemType.SCP244b => 5f + profile.Curiosity * 7f,
            ItemType.Snowball or ItemType.Coal or ItemType.SpecialCoal => 6f + profile.Curiosity * 3f,
            _ => 0f
        };
    }

    private bool MakeRoomFor(ItemType type, float now, bool commit)
    {
        var category = UsefulLoot.Category(type);
        if (category == ItemCategory.Ammo || category == ItemCategory.Armor && Player.Items.Any(i => ArmorRank(i.Type) > 0)) return true;
        int limit = category == ItemCategory.None ? int.MaxValue : Math.Abs((int)InventoryLimits.GetCategoryLimit(category, Player.ReferenceHub));
        if (limit == 0) return false;
        bool restricted = Player.Items.Count(i => i.Base.CountsTowardsCategoryLimit && i.Base.Category == category) >= limit;
        if (!restricted && !Player.IsInventoryFull || type == ItemType.Coin) return true;
        bool rareWeapon = type is ItemType.MicroHID or ItemType.GunSCP127 or ItemType.ParticleDisruptor;
        var bestGun = rareWeapon ? FindGun() : null;
        Item? replace = null;
        float weakest = float.PositiveInfinity;
        foreach (var item in Player.Items)
        {
            if (restricted && (!item.Base.CountsTowardsCategoryLimit || item.Base.Category != category) || !item.Base.AllowDropping ||
                item == carriedMap || item.Serial == ActivePerk<NaughtyHunter>(Player)?.CurrentGun) continue;
            float cost = item.Type switch
            {
                ItemType.Radio when now >= listeningUntil => 1f,
                ItemType.Flashlight or ItemType.Lantern when !RoundParticipants.BlackoutActive => 2f,
                ItemType.GrenadeFlash or ItemType.Snowball or ItemType.Coal when rareWeapon || UsefulLoot.IsCard(type) => 4f,
                ItemType.KeycardJanitor when UsefulLoot.IsCard(type) => 4f,
                _ when item is KeycardItem card && !card.Base.Customizable && (rareWeapon || type == ItemType.SCP1344) &&
                    card.Type != ItemType.SurfaceAccessPass && cards.Exists(other => other != card &&
                        other.Type != ItemType.SurfaceAccessPass && (other.Permissions & card.Permissions) == card.Permissions) => 3f,
                ItemType.Medkit when !KnowsPizza(item.Serial) && type == ItemType.SCP1344 && HasUsableItem(ItemType.MicroHID) &&
                    Player.Health >= Player.MaxHealth * .7f && Player.Items.Any(spare => spare != item &&
                        (spare.Type == ItemType.SCP500 || spare.Type == ItemType.Medkit &&
                            !KnowsPizza(spare.Serial))) => 5f,
                _ when Exhausted(item) => .5f,
                _ when item is FirearmItem && category == ItemCategory.Firearm &&
                    Strength(type) + (type == ItemType.GunSCP127 ? 2f + 3f * profile.Curiosity : 0f) >
                    Strength(item.Type) + 1f => Strength(item.Type),
                _ when rareWeapon && bestGun != null && item != bestGun && item is FirearmItem &&
                    item.Type is not (ItemType.GunSCP127 or ItemType.ParticleDisruptor) => 5f + Strength(item.Type),
                _ => float.PositiveInfinity
            };
            if (cost < weakest && CanLetGoOf(item)) (replace, weakest) = (item, cost);
        }
        if (replace == null) return false;
        if (!commit) return true;
        if (Player.DropItem(replace) is not { } dropped) return false;
        ignoredLoot[dropped.Serial] = now + 35f;
        return true;
    }
}

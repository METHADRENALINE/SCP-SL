using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using MapGeneration;
using Shop = SwiftArcadeMode.Features.Humans.Perks.Content.Shopkeeper.Shopkeeper;
using Sense = SwiftArcadeMode.Features.Humans.Perks.Content.SixthSense.SixthSense;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using SwiftArcadeMode.Features;
using SwiftArcadeMode.Features.Humans.Perks.Content;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly Dictionary<ushort, Player> knownPizzas = new();
    private ushort offeredKit, uncheckedKit;
    private float offerUntil;
    private bool headshots;
    private float shopUntil, revisitShop;
    private float blastUntil;
    private Vector3 droppedBomb;

    private bool FitsLoadout(Type type)
    {
        if (type == typeof(Medic) || type == typeof(Turret) || type == typeof(Resupplier) ||
            type == typeof(FastHands) || type == typeof(MicroMissiles) || type == typeof(Headtapper) ||
            type == typeof(HitAndRun) || type == typeof(RaceCar) || type == typeof(Reaper) ||
            type == typeof(Vampire) || type == typeof(Furnace))
            return FindGun(ordinaryOnly: true) != null;
        if (type == typeof(Detonator)) return ActivePerk<Furnace>(Player) != null;
        if (type == typeof(BombHen)) return ActivePerk<BombDuck>(Player) != null;
        if (type == typeof(Mitosis)) return Player.Items.Any(i => i.Type is ItemType.Medkit or ItemType.Painkillers);
        if (type == typeof(GunGame) || type == typeof(NaughtyHunter)) return FindGun() == null;
        if (type == typeof(Shop)) return area?.Room.Name == RoomName.HczCheckpointToEntranceZone;
        if (type == typeof(Trailblazer)) return Player.Items.Count(i => i.Type == ItemType.Medkit) >= 2;
        if (type == typeof(Bully) || type == typeof(Bomba) || type == typeof(Telefragger) ||
            type == typeof(Exhibitionist)) return profile.Boldness > .65f;
        if (type == typeof(Sense) || type == typeof(Ghostly) || type == typeof(Ninjutsu) ||
            type == typeof(Phoenix) || type == typeof(Resilience)) return profile.SelfPreservation > .35f;
        if (type == typeof(Marathoner)) return !Soldier || Player.StaminaRemaining < .5f;
        return false;
    }

    private Vector3 AttackPoint(Player target, Vector3 fallback)
    {
        if (!headshots || target != focusedEnemy || !target.IsHuman || Player.CurrentItem is not FirearmItem) return fallback;
        var head = target.Camera.position - Vector3.up * (.045f * target.Scale.y);
        return ClearLine(Player.Camera.position, head) ? head : fallback;
    }

    private bool WantsTreatment()
    {
        if (Player.HasEffect<CustomPlayerEffects.CardiacArrest>()) return true;
        float fraction = Player.Health / Player.MaxHealth;
        if (fraction > .56f + .27f * profile.SelfPreservation) return false;
        if (ActivePerk<Regeneration>(Player) is { } regen && fraction >= regen.HealthThresholdPercentage &&
            fraction >= .63f - .28f * profile.Intelligence) return false;
        return true;
    }

    private bool WouldBacktrack(ItemType type)
    {
        if (ActivePerk<Trailblazer>(Player) is not { TeleportExists: true } trail || trail.TrackedType != type)
            return false;
        if (trail.TrackedElevator != null) return true;
        var zone = Service.Map.At(trail.TeleportPoint)?.Room.Zone;
        return zone == FacilityZone.LightContainment && DecontaminationWarning ||
            zone != FacilityZone.Surface && (WarheadWarning || area?.Room.Zone == FacilityZone.Surface) ||
            zone != area?.Room.Zone && Player.Health >= Player.MaxHealth * .55f && profile.Intelligence > .35f;
    }

    private bool ClaimCheckpoint(float now)
    {
        if (area?.Room.Name != RoomName.HczCheckpointToEntranceZone || now < alertUntil || now < forgetAt ||
            WarheadWarning || DecontaminationWarning || grenadePrimed || Intent == Intent.Escort ||
            ActivePerk<Shop>(Player) is not { Shop: null } || Player.Room is not { } room ||
            Shop.ClaimStatus.TryGetValue(room, out var owner) && owner != null) return false;
        if (now >= shopUntil)
        {
            if (now < revisitShop) return false;
            revisitShop = now + 55f;
            if (random.NextDouble() > .22 + .51 * profile.Intelligence + .23 * profile.Curiosity) return false;
            shopUntil = now + 10.6f;
        }
        if (TryLoot(now, false) || TryLocker(now, passing: true)) return true;
        Set(Intent.Patrol, null, quiet: true, aim: area.Exits.Count > 0 ? area.Exits[0].Entrance + Vector3.up : null);
        return true;
    }

    [HarmonyPatch(typeof(BombHen), nameof(BombHen.Effect))]
    private static class WatchEgg
    {
        private static void Postfix(BombHen __instance)
        {
            if (NpcPlugin.Instance?.Service.Find(__instance.Player.ReferenceHub) is not { } agent ||
                !agent.Player.IsHuman || ActivePerk<BombDuck>(agent.Player) != null ||
                agent.random.NextDouble() > .55 + .44 * agent.profile.Intelligence) return;
            agent.droppedBomb = agent.Player.Position;
            agent.blastUntil = Time.realtimeSinceStartup + 5.1f;
        }
    }

    [HarmonyPatch(typeof(Sense), nameof(Sense.ReadyMessage), MethodType.Getter)]
    private static class SixthSenseHint
    {
        private static void Postfix(Sense __instance, string __result)
        {
            if (string.IsNullOrEmpty(__result) ||
                NpcPlugin.Instance?.Service.Find(__instance.Player.ReferenceHub) is not { } agent ||
                !agent.Player.IsHuman || agent.area?.Room.Name == RoomName.Pocket ||
                agent.random.NextDouble() > .23 + .72 * agent.profile.Intelligence) return;
            agent.readyUntil = Mathf.Max(agent.readyUntil, Time.realtimeSinceStartup + 4f);
        }
    }

    private void ResetPerkTactics()
    {
        knownPizzas.Clear();
        offeredKit = uncheckedKit = 0;
        offerUntil = shopUntil = revisitShop = blastUntil = 0;
        headshots = false;
    }

    private bool KnowsPizza(ushort serial)
    {
        if (ActivePerk<PizzaMan>(Player)?.Pizzas.Contains(serial) == true) return true;
        if (!knownPizzas.TryGetValue(serial, out var owner)) return false;
        if (!owner.IsDestroyed && ActivePerk<PizzaMan>(owner)?.Pizzas.Contains(serial) == true) return true;
        knownPizzas.Remove(serial);
        return false;
    }

    internal void SeeMedkit(Player source, ushort serial)
    {
        if (Player.IsDestroyed || !Player.IsAlive || !Player.IsHuman || Player == source ||
            !CanNotice(source, Player.Camera.position, Player.Camera.forward, Mathf.Min(10f, SightRange()))) return;
        offeredKit = serial;
        offerUntil = Time.realtimeSinceStartup + 15f;
    }

    internal void CollectMedkit(ushort serial)
    {
        if (!RoundParticipants.HasPerks || KnowsPizza(serial)) return;
        bool offered = offeredKit == serial && Time.realtimeSinceStartup < offerUntil;
        if (offered || random.NextDouble() < .28f + .62f * profile.Intelligence + .1f * profile.Curiosity)
            uncheckedKit = serial;
    }

    internal void ReadMedkitHint(ushort serial)
    {
        if (serial == uncheckedKit) uncheckedKit = 0;
        if (!RoundParticipants.HasPerks || KnowsPizza(serial)) return;
        foreach (var owner in PerkManager.Inventories.Keys)
        {
            if (owner == Player || ActivePerk<PizzaMan>(owner)?.Pizzas.Contains(serial) != true) continue;
            knownPizzas[serial] = owner;
            Journal?.Emit("npc.pizza", new { serial, action = "identified" });
            break;
        }
    }

    private float PizzaRoom => FieldTactics.PizzaRoom(Player.ArtificialHealth, Player.MaxArtificialHealth);

    private bool PreparePizza(float now)
    {
        if (!RoundParticipants.HasPerks || now < forgetAt || now < equipUntil || ActivePerk<Vampire>(Player) != null) return false;
        bool pending = uncheckedKit != 0;
        foreach (var kit in Player.Items)
        {
            if (kit.Type != ItemType.Medkit) continue;
            if (uncheckedKit == kit.Serial)
            {
                pending = false;
                if (kit != Player.CurrentItem)
                {
                    Equip(kit, now);
                    if (Player.CurrentItem != kit) return false;
                }
                ReadMedkitHint(kit.Serial);
                readyWeaponAt = now + .75f;
                if (now < equipUntil)
                {
                    nextPreparation = equipUntil;
                    return true;
                }
            }
            if (!KnowsPizza(kit.Serial) || WouldBacktrack(kit.Type) || !ReadyToUse(kit)) continue;
            float chance = FieldTactics.PizzaChance(PizzaRoom, profile.SelfPreservation,
                profile.Intelligence, Player.StaminaRemaining < .35f);
            if (chance <= 0f || preparing != kit.Serial && random.NextDouble() >= chance) continue;
            if (!UseSupply(kit, now, true)) continue;
            nextPreparation = preparing != 0 ? now : healUntil + profile.Range(.8f, 4f);
            if (preparing == 0) Journal?.Emit("npc.pizza", new { kit.Serial, action = "eat", own = !knownPizzas.ContainsKey(kit.Serial) });
            return true;
        }
        if (pending) uncheckedKit = 0;
        return false;
    }
}

using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Interactables.Interobjects;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Features.Wrappers;
using MapGeneration;
using MEC;
using Methadrenaline.Server.Core;
using PlayerRoles.FirstPersonControl;
using PlayerStatsSystem;
using RelativePositioning;
using SwiftArcadeMode.Features;
using SwiftArcadeMode.Features.Humans.Perks.Content;
using SwiftArcadeMode.Features.Humans.Perks.Content.Shopkeeper;
using SwiftArcadeMode.Utils.Extensions;
using UnityEngine;
using PerkTimer = SwiftArcadeMode.Utils.Structures.Timer;

namespace Methadrenaline.Server;

[HarmonyPatch(typeof(Bully), nameof(Bully.Tick))]
internal static class BullyPushPatch
{
    private static void Prefix(Bully __instance, Dictionary<Player, Vector3> ___pushes)
    {
        if (___pushes.Count == 0) return;
        var owner = __instance.Player;
        if (owner.IsDestroyed || !owner.IsAlive)
        {
            ___pushes.Clear();
            return;
        }

        var origin = owner.Position;
        float impulse = __instance.Strength * Time.fixedDeltaTime;
        List<Player>? expired = null;
        foreach (var push in ___pushes)
        {
            var target = push.Key;
            if (!target.IsDestroyed && target.IsAlive)
            {
                var position = target.Position;
                if (BullyPush.InReach((origin - position).sqrMagnitude, (push.Value - position).sqrMagnitude,
                    __instance.Distance, impulse) && SafeCabinPush(target, position, push.Value, impulse)) continue;
            }
            (expired ??= new List<Player>()).Add(target);
        }
        if (expired != null)
            foreach (var target in expired) ___pushes.Remove(target);
    }

    private static bool SafeCabinPush(Player target, Vector3 position, Vector3 destination, float impulse)
    {
        if (target.RoleBase is not IFpcRole role || !WaypointBase.TryGetWaypoint<ElevatorWaypoint>(
            role.FpcModule.RelativePosition.WaypointId, out var waypoint)) return true;
        var cabin = ((IMovableWaypoint)waypoint).transform.GetComponent<ElevatorChamber>();
        return cabin != null && (cabin.IsReadyForUserInput ||
            BullyPush.InCabin(destination.y - position.y, impulse, cabin.WorldspaceBounds.Contains(destination)));
    }
}

[HarmonyPatch(typeof(Phoenix), "OnPlayerDying")]
internal static class PhoenixWarheadPatch
{
    private static bool Prefix(PlayerDyingEventArgs ev) => ev.DamageHandler is not WarheadDamageHandler;
}

[HarmonyPatch(typeof(Shopkeeper), nameof(Shopkeeper.ShopLevel), MethodType.Setter)]
internal static class ShopkeeperLevelPatch
{
    private static void Prefix(ref int value) => value = Mathf.Clamp(value, 1, ShopItem.PresetTiers.Length);
}

[HarmonyPatch(typeof(Shopkeeper), nameof(Shopkeeper.ShopExperience), MethodType.Setter)]
internal static class ShopkeeperExperiencePatch
{
    private static bool Prefix(Shopkeeper __instance) => __instance.ShopLevel < ShopItem.PresetTiers.Length;
}

[HarmonyPatch(typeof(ShopItem), "OnSearchedPickup")]
internal static class ShopkeeperTradeAmmoPatch
{
    private static void Prefix(ShopItem __instance, PlayerSearchedPickupEventArgs ev, out ushort? __state)
    {
        __state = __instance.Item is FirearmPickup firearm && firearm == ev.Pickup && ev.Player.CurrentItem != null
            ? firearm.Serial
            : null;
    }

    private static void Postfix(ShopItem __instance, PlayerSearchedPickupEventArgs ev, ushort? __state)
    {
        if (__state is not { } serial || __instance.Item != null || ArcadeGate.Controller is not { Active: true } controller) return;

        var player = ev.Player;
        int epoch = controller.Epoch;
        Timing.CallDelayed(0f, () =>
        {
            if (!controller.IsCurrent(epoch) || !player.IsAlive) return;
            if (player.Items.FirstOrDefault(item => item.Serial == serial) is FirearmItem firearm &&
                firearm.AmmoType != ItemType.None && firearm.MaxAmmo > 0)
                player.AddAmmo(firearm.AmmoType, (ushort)firearm.MaxAmmo);
        });
    }
}

[HarmonyPatch(typeof(Trailblazer), "OnUsedItem")]
internal static class TrailblazerItemPatch
{
    private static readonly AccessTools.FieldRef<PerkCooldownBase, PerkTimer> CooldownTimer =
        AccessTools.FieldRefAccess<PerkCooldownBase, PerkTimer>("CooldownTimer");

    private static bool Prefix(Trailblazer __instance, PlayerUsedItemEventArgs ev)
    {
        if (ev.Player == __instance.Player) UseItem(__instance, ev.UsableItem.Type);
        return false;
    }

    internal static void KeycardInspected(PlayerInspectedKeycardEventArgs ev)
    {
        if (FindPerk(ev.Player) is { } perk) UseItem(perk, ev.KeycardItem.Type);
    }

    internal static void PlayerDied(PlayerDeathEventArgs ev)
    {
        if (FindPerk(ev.Player) is not { } perk) return;

        perk.TeleportExists = false;
        perk.TeleportPoint = default;
        perk.TrackedType = ItemType.None;
        perk.TrackedElevator = null;
    }

    private static Trailblazer? FindPerk(Player player) =>
        PerkManager.Inventories.TryGetValue(player, out var inventory)
            ? inventory.GetPerk(typeof(Trailblazer)) as Trailblazer
            : null;

    private static void UseItem(Trailblazer perk, ItemType type)
    {
        if (perk.TeleportExists)
        {
            if (perk.TrackedType == type) perk.Trigger();
            return;
        }

        var player = perk.Player;
        if (player.Room?.Name == RoomName.Pocket)
        {
            perk.SendMessage("Cannot create teleport point in this room!");
            return;
        }

        var elevator = player.GetElevator();
        perk.TrackedElevator = elevator;
        perk.TeleportPoint = elevator == null ? player.Position : player.Position - elevator.Base.transform.position;
        perk.TrackedType = type;
        perk.TeleportExists = true;
        perk.SendMessage($"Teleport point has been created{(!CooldownTimer(perk).Ended ? " (teleport on cooldown)" : "")}!");
    }
}

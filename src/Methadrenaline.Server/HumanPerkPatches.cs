using System.Linq;
using HarmonyLib;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Features.Wrappers;
using MapGeneration;
using MEC;
using PlayerStatsSystem;
using SwiftArcadeMode.Features;
using SwiftArcadeMode.Features.Humans.Perks.Content;
using SwiftArcadeMode.Features.Humans.Perks.Content.Shopkeeper;
using SwiftArcadeMode.Utils.Extensions;
using UnityEngine;
using PerkTimer = SwiftArcadeMode.Utils.Structures.Timer;

namespace Methadrenaline.Server;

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

        // SwiftArcade collects payment during the search event, before the game adds the purchased item.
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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using PlayerRoles;
using SwiftArcadeMode.Features;
using SwiftArcadeMode.Features.SCPs.Upgrades;

namespace Methadrenaline.Server;

internal static class ScpRoleUpgrades
{
    internal static void Enable()
    {
        var inventory = new PerkInventory(null);
        Register(new Pursuit(inventory));
        Register(new Outburst(inventory));
        Register(new Scp079Recharge(inventory));
        Register(new Scp079Efficiency(inventory));
        PlayerEvents.ChangedRole += ChangedRole;
        PlayerEvents.Left += Left;
    }

    internal static void Disable()
    {
        PlayerEvents.ChangedRole -= ChangedRole;
        PlayerEvents.Left -= Left;
    }

    private static void ChangedRole(PlayerChangedRoleEventArgs ev)
    {
        if (ev.OldRole is RoleTypeId.Scp096 or RoleTypeId.Scp079) EndLife(ev.Player);
    }

    private static void Left(PlayerLeftEventArgs ev) => EndLife(ev.Player);

    private static void EndLife(Player player)
    {
        if (!PerkManager.Inventories.TryGetValue(player, out var inventory)) return;
        for (int i = inventory.Perks.Count - 1; i >= 0; i--)
        {
            var perk = inventory.Perks[i];
            if (!RequiredRole(perk.GetType()).HasValue) continue;
            inventory.Perks.RemoveAt(i);
            perk.Remove();
        }
        RetainChoices(inventory.UpgradeQueue, path => !RequiredRole(path.Perk.Perk).HasValue);
    }

    internal static RoleTypeId? RequiredRole(Type? type)
    {
        if (type == typeof(Pursuit) || type == typeof(Outburst)) return RoleTypeId.Scp096;
        if (type == typeof(Scp079Recharge) || type == typeof(Scp079Efficiency)) return RoleTypeId.Scp079;
        return null;
    }

    internal static void RetainChoices(UpgradeQueue queue, Predicate<UpgradePathAttribute> retain)
    {
        var items = queue.Upgrades;
        for (int i = items.Count; i > 0; i--)
        {
            var choices = Array.FindAll(items.Dequeue().Choices, retain);
            if (choices.Length > 0) items.Enqueue(new UpgradeQueue.Item(choices));
        }
    }

    internal static int QueueChoices(Player player, int count)
    {
        var inventory = player.GetPerkInventory();
        var queue = inventory.UpgradeQueue;
        var paths = UpgradePathManager.RegisteredUpgrades.Where(path => path.Roles.Contains(player.Role)).ToArray();
        RetainChoices(queue, path => paths.Contains(path) && ScpRoleUpgradeChoices.CanAdvance(inventory, path));

        int freeSlots = Math.Max(0, inventory.Limit - inventory.LimitUsage);
        int remaining = 0;
        var unopened = new List<int>();
        foreach (var path in paths)
        {
            Type type = path.Perk.Perk;
            if (inventory.GetPerk(type) is UpgradePathPerkBase owned)
                remaining += Math.Max(0, owned.AllUpgrades.Length - 1 - owned.Progress);
            else if (freeSlots > 0)
            {
                // Read the unowned branch's tiers without activating the perk.
                var preview = (UpgradePathPerkBase)Activator.CreateInstance(type, inventory)!;
                unopened.Add(preview.AllUpgrades.Length);
            }
        }
        remaining += unopened.OrderByDescending(tiers => tiers).Take(freeSlots).Sum();
        int previous = queue.Upgrades.Count;
        int toQueue = Math.Min(count, remaining - previous);
        for (int i = 0; i < toQueue; i++)
            queue.Create(paths.Length, new List<UpgradePathAttribute>());
        return queue.Upgrades.Count - previous;
    }

    private static void Register(UpgradePathPerkBase path)
    {
        Type type = path.GetType();
        var perk = type.GetCustomAttribute<PerkAttribute>()!;
        perk.Perk = type;
        perk.Profile = new PerkManager.PerkProfile(perk.Rarity, path.Name, path.Description);
        PerkManager.RegisteredPerks.Add(perk.ID.ToLowerInvariant(), perk);
        var upgrade = type.GetCustomAttribute<UpgradePathAttribute>()!;
        upgrade.Perk = perk;
        UpgradePathManager.RegisteredUpgrades.Add(upgrade);
    }
}

[HarmonyPatch(typeof(UpgradeQueue), nameof(UpgradeQueue.Create))]
internal static class ScpRoleUpgradeChoices
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var count = AccessTools.PropertyGetter(typeof(List<UpgradePathAttribute>), "Count");
        return new CodeMatcher(instructions)
            .MatchStartForward(new CodeMatch(OpCodes.Callvirt, count))
            .ThrowIfInvalid("UpgradeQueue.Create no longer checks the choice count.")
            .SetInstructionAndAdvance(new CodeInstruction(OpCodes.Ldarg_0))
            .Insert(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ScpRoleUpgradeChoices), nameof(Available))))
            .InstructionEnumeration();
    }

    private static int Available(List<UpgradePathAttribute> choices, UpgradeQueue queue)
    {
        if (queue.Parent.TryGetPerkInventory(out var inventory))
            choices.RemoveAll(path => !CanAdvance(inventory, path));
        return choices.Count;
    }

    internal static bool CanAdvance(PerkInventory inventory, UpgradePathAttribute path) =>
        inventory.GetPerk(path.Perk.Perk) is UpgradePathPerkBase owned ? !owned.Maxed : inventory.LimitUsage < inventory.Limit;
}

[HarmonyPatch(typeof(UpgradeQueue), nameof(UpgradeQueue.Choose))]
internal static class ScpQueuedUpgradeChoices
{
    private static bool Prefix(UpgradeQueue __instance, int __0, ref string __1, ref bool __result)
    {
        if (__instance.Upgrades.Count == 0 || __0 < 0 || __0 >= __instance.Upgrades.Peek().Choices.Length ||
            !__instance.Parent.TryGetPerkInventory(out var inventory) ||
            ScpRoleUpgradeChoices.CanAdvance(inventory, __instance.Upgrades.Peek().Choices[__0])) return true;

        RemoveUnavailableChoices(__instance, inventory);
        __1 = string.Empty;
        __result = false;
        return false;
    }

    private static void Postfix(UpgradeQueue __instance, bool __result)
    {
        if (__result && __instance.Parent.TryGetPerkInventory(out var inventory))
            RemoveUnavailableChoices(__instance, inventory);
    }

    private static void RemoveUnavailableChoices(UpgradeQueue queue, PerkInventory inventory) =>
        ScpRoleUpgrades.RetainChoices(queue, path => ScpRoleUpgradeChoices.CanAdvance(inventory, path));
}

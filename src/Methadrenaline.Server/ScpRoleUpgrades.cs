using System;
using System.Collections.Generic;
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
        if (queue.Parent.Role is (RoleTypeId.Scp096 or RoleTypeId.Scp079) && queue.Parent.TryGetPerkInventory(out var inventory))
            choices.RemoveAll(path => IsMaxed(inventory, path));
        return choices.Count;
    }

    internal static bool IsMaxed(PerkInventory inventory, UpgradePathAttribute path) =>
        inventory.GetPerk(path.Perk.Perk) is UpgradePathPerkBase { Maxed: true };
}

[HarmonyPatch(typeof(UpgradeQueue), nameof(UpgradeQueue.Choose))]
internal static class Scp079QueuedUpgradeChoices
{
    private static void Postfix(UpgradeQueue __instance, bool __result)
    {
        if (__result && __instance.Parent.Role == RoleTypeId.Scp079 && __instance.Parent.TryGetPerkInventory(out var inventory))
            ScpRoleUpgrades.RetainChoices(__instance, path => !ScpRoleUpgradeChoices.IsMaxed(inventory, path));
    }
}

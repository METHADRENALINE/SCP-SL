using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using InventorySystem;
using InventorySystem.Disarming;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;

namespace Methadrenaline.Server;

[HarmonyPatch(typeof(DisarmedPlayers), "ValidateEntry")]
internal static class PreserveBraceletRangePatch
{
    private static void Postfix(DisarmedPlayers.DisarmedEntry entry, ref bool __result)
    {
        if (__result) return;
        var plugin = ServerPlugin.Instance;
        if (plugin?.Escort.ProtectsCuffs(entry) == true ||
            plugin?.Bracelets?.KeepCuffs(entry) == true) __result = true;
    }
}

[HarmonyPatch]
internal static class PreserveEscortCuffsOnInventoryChange
{
    private static MethodBase TargetMethod() => AccessTools.Method(
        AccessTools.Inner(typeof(DisarmedPlayers), "<>c"), "<Init>b__2_1", new[] { typeof(ReferenceHub) });

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var remove = AccessTools.Method(typeof(List<DisarmedPlayers.DisarmedEntry>), nameof(List<DisarmedPlayers.DisarmedEntry>.RemoveAt));
        var release = AccessTools.Method(typeof(PreserveEscortCuffsOnInventoryChange), nameof(Release));
        int replacements = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(remove))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = release;
                replacements++;
            }
            yield return instruction;
        }
        if (replacements != 1) throw new InvalidOperationException("The native inventory release path changed.");
    }

    private static void Release(List<DisarmedPlayers.DisarmedEntry> entries, int index)
    {
        if (ServerPlugin.Instance?.Escort.ProtectsCuffs(entries[index]) != true) entries.RemoveAt(index);
    }
}

[HarmonyPatch(typeof(DisarmedPlayers), nameof(DisarmedPlayers.SetDisarmedStatus))]
internal static class PreserveEscortNativeCuffs
{
    private static bool Prefix(Inventory __0, Inventory? __1)
    {
        var owner = ServerPlugin.Instance?.Escort.CuffOwner(Player.Get(__0.netId));
        return owner == null || owner.ReferenceHub.inventory == __1;
    }
}

[HarmonyPatch]
internal static class PreserveEscortLabApiCuffs
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.PropertySetter(typeof(Player), nameof(Player.IsDisarmed));
        yield return AccessTools.PropertySetter(typeof(Player), nameof(Player.DisarmedBy));
    }

    private static bool Prefix(Player __instance) => ServerPlugin.Instance?.Escort.Locked(__instance) != true;
}

[HarmonyPatch(typeof(PlayerEvents), nameof(PlayerEvents.OnHurting))]
internal static class BraceletExecutionDamagePatch
{
    private static bool Prefix(PlayerHurtingEventArgs __0)
    {
        var ev = __0;
        if (ServerPlugin.Instance?.Bracelets?.IsExecuting(ev.Player) != true) return true;
        ev.IsAllowed = true;
        return false;
    }
}

[HarmonyPatch(typeof(PlayerEvents), nameof(PlayerEvents.OnDying))]
internal static class BraceletExecutionDeathPatch
{
    private static bool Prefix(PlayerDyingEventArgs __0)
    {
        var ev = __0;
        if (ServerPlugin.Instance?.Bracelets?.IsExecuting(ev.Player) != true) return true;
        ev.IsAllowed = true;
        return false;
    }
}

[HarmonyPatch(typeof(PlayerEvents), nameof(PlayerEvents.OnChangingRole))]
internal static class BraceletExecutionRolePatch
{
    private static void Postfix(PlayerChangingRoleEventArgs __0)
    {
        var ev = __0;
        if (ev.ChangeReason == PlayerRoles.RoleChangeReason.Died && ServerPlugin.Instance?.Bracelets?.IsExecuting(ev.Player) == true)
        {
            ev.IsAllowed = true;
            ev.NewRole = PlayerRoles.RoleTypeId.Spectator;
        }
        else if (ev.ChangeReason != PlayerRoles.RoleChangeReason.Died && ServerPlugin.Instance?.Bracelets?.IsCommitted(ev.Player) == true)
            ev.IsAllowed = false;
    }
}

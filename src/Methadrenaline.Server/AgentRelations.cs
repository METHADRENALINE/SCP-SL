using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using PlayerRoles;
using PlayerStatsSystem;

namespace Methadrenaline.Server;

[HarmonyPatch]
internal static class AgentRelations
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        var hubs = new[] { typeof(ReferenceHub), typeof(ReferenceHub) };
        yield return AccessTools.Method(typeof(HitboxIdentity), nameof(HitboxIdentity.IsEnemy), hubs);
        yield return AccessTools.Method(typeof(HitboxIdentity), nameof(HitboxIdentity.IsDamageable), hubs);
    }

    private static void Postfix(ReferenceHub __0, ReferenceHub __1, ref bool __result)
    {
        if (!__result && __0 != null && __1 != null && __0 != __1 &&
            ServerPlugin.Instance?.Modifiers.Agent is { } agent &&
            (agent.ReferenceHub == __0 || agent.ReferenceHub == __1)) __result = true;
    }
}

[HarmonyPatch(typeof(AttackerDamageHandler), "ProcessDamage")]
internal static class AgentDamage
{
    private static bool Hostile(RoleTypeId attacker, RoleTypeId victim, AttackerDamageHandler handler, ReferenceHub target)
    {
        if (HitboxIdentity.IsEnemy(attacker, victim)) return true;
        if (ServerPlugin.Instance?.Modifiers.Agent is not { } agent) return false;
        var source = handler.Attacker;
        return source.NetId != target.netId && (target == agent.ReferenceHub ||
            source.NetId == agent.NetworkId && source.LifeIdentifier == agent.LifeId);
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var original = AccessTools.Method(typeof(HitboxIdentity), nameof(HitboxIdentity.IsEnemy),
            new[] { typeof(RoleTypeId), typeof(RoleTypeId) });
        foreach (var instruction in instructions)
        {
            if (!instruction.Calls(original)) { yield return instruction; continue; }
            yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
            yield return new CodeInstruction(OpCodes.Ldarg_1);
            yield return CodeInstruction.Call(typeof(AgentDamage), nameof(Hostile));
        }
    }
}

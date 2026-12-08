using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using CentralAuth;
using HarmonyLib;
using RemoteAdmin.Communication;

namespace Methadrenaline.Npcs;

[HarmonyPatch(typeof(RaPlayerList), "ReceiveData", new[] { typeof(CommandSender), typeof(string) })]
internal static class ActorRemoteAdmin
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var getMode = AccessTools.PropertyGetter(typeof(ReferenceHub), nameof(ReferenceHub.Mode));
        var listMode = AccessTools.Method(typeof(ActorRemoteAdmin), nameof(ListMode));
        int replacements = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(getMode))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = listMode;
                replacements++;
            }
            yield return instruction;
        }
        if (replacements != 1) throw new InvalidOperationException("Remote Admin player list filter changed.");
    }

    private static ClientInstanceMode ListMode(ReferenceHub hub) =>
        hub.connectionToClient is ActorConnection ? ClientInstanceMode.Dummy : hub.Mode;
}

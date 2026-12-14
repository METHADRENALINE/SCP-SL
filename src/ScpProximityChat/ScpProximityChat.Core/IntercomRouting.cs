using System.Reflection.Emit;
using HarmonyLib;
using PlayerRoles;
using PlayerRoles.Voice;
using VoiceChat;

namespace ScpProximityChat.Core;

[HarmonyPatch(typeof(Intercom))]
internal static class IntercomRouting
{
    [HarmonyTranspiler]
    [HarmonyPatch("CheckPlayer")]
    private static IEnumerable<CodeInstruction> AllowLocalScp(IEnumerable<CodeInstruction> instructions)
    {
        return new CodeMatcher(instructions)
            .MatchStartForward(new CodeMatch(OpCodes.Isinst, typeof(IIntercomVoiceModule)))
            .ThrowIfInvalid("The intercom voice module check was not found.")
            .SetAndAdvance(OpCodes.Ldarg_1, null)
            .Insert(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(IntercomRouting), nameof(ResolveModule))))
            .InstructionEnumeration();
    }

    private sealed class LocalIntercom : IIntercomVoiceModule
    {
        internal static readonly LocalIntercom Instance = new();
        public bool WantsToUseIntercom => true;
    }

    private static IIntercomVoiceModule? ResolveModule(VoiceModuleBase module, ReferenceHub hub)
    {
        if (Player.Get(hub) is { IsSCP: true } player)
            return IsSpeakingLocally(player) ? LocalIntercom.Instance : null;
        return module as IIntercomVoiceModule;
    }

    private static bool IsSpeakingLocally(Player player) =>
        player.IsProximityChatEnabled() && player.VoiceModule?.CurrentChannel == VoiceChatChannel.Proximity;

    [HarmonyPostfix]
    [HarmonyPatch(nameof(Intercom.CheckPerms))]
    private static void StopWhenSwitchingToTeamChat(ReferenceHub hub, ref bool __result)
    {
        if (__result && Player.Get(hub) is { IsSCP: true } player)
            __result = IsSpeakingLocally(player);
    }
}

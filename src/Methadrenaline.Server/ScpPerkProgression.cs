using System.Collections.Generic;
using HarmonyLib;
using LabApi.Events;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using Methadrenaline.Server.Core;
using PlayerRoles;
using PlayerStatsSystem;
using SwiftArcadeMode.Features.SCPs.Upgrades;

namespace Methadrenaline.Server;

internal static class ScpPerkProgression
{
    internal static int Cost { get; private set; } = 1;
    private static readonly LabEventHandler<PlayerDyingEventArgs> OriginalKill =
        AccessTools.MethodDelegate<LabEventHandler<PlayerDyingEventArgs>>(AccessTools.Method(typeof(UpgradePathGiver), "OnPlayerDying"));
    private static readonly LabEventHandler<WaveRespawnedEventArgs> OriginalWave =
        AccessTools.MethodDelegate<LabEventHandler<WaveRespawnedEventArgs>>(AccessTools.Method(typeof(UpgradePathGiver), "OnWaveRespawned"));

    internal static void Enable()
    {
        Cost = 1;
        PlayerEvents.Dying -= OriginalKill;
        ServerEvents.WaveRespawned -= OriginalWave;
        PlayerEvents.Death += OnDeath;
    }

    internal static void Disable() => PlayerEvents.Death -= OnDeath;

    private static void OnDeath(PlayerDeathEventArgs ev)
    {
        if (!UpgradePathGiver.AllowLeveling || !ev.OldRole.IsHuman() || ev.Player.IsHost ||
            (ev.Player.IsNpc || ev.Player.IsDummy) && !RoundParticipants.IsRegistered(ev.Player)) return;
        if (ev.Attacker?.IsSCP != true && !(ev.DamageHandler is UniversalDamageHandler damage &&
            damage.TranslationId == DeathTranslations.PocketDecay.Id)) return;
        UpgradePathGiver.SCPTeamExperience++;
        ev.Attacker?.SendHitMarker(2f);
    }

    internal static void LockCost(int level)
    {
        int humans = 0, scps = 0;
        foreach (var player in EventDirector.Participants)
        {
            if (!player.IsAlive) continue;
            if (player.IsHuman) humans++;
            else if (player.ReferenceHub.IsSCP(false)) scps++;
        }
        Cost = ScpUpgradeCost.Next(level, humans, scps);
    }
}

[HarmonyPatch(typeof(UpgradePathGiver), "set_SCPLevel")]
internal static class LockScpUpgradeCostPatch
{
    private static void Prefix(int value)
    {
        if (ArcadeGate.Controller?.Active == true && value != UpgradePathGiver.SCPLevel)
            ScpPerkProgression.LockCost(value);
    }
}

[HarmonyPatch(typeof(UpgradePathGiver), "get_Requirement")]
internal static class ScpUpgradeRequirementPatch
{
    internal static int Current() => ArcadeGate.Controller?.Active == true ? ScpPerkProgression.Cost : UpgradePathGiver.SCPLevel * 4;
    private static bool Prefix(ref int __result) { __result = Current(); return false; }
}

[HarmonyPatch(typeof(UpgradePathGiver), "set_SCPTeamExperience")]
internal static class SpendScpExperiencePatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        => instructions.MethodReplacer(AccessTools.PropertyGetter(typeof(UpgradePathGiver), nameof(UpgradePathGiver.Requirement)),
            AccessTools.Method(typeof(ScpUpgradeRequirementPatch), nameof(ScpUpgradeRequirementPatch.Current)));
}

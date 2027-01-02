using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using LabApi.Features.Console;
using LabApi.Features.Wrappers;
using Methadrenaline.Server.Core;
using PlayerRoles;
using PlayerRoles.PlayableScps;
using PlayerRoles.RoleAssign;

namespace Methadrenaline.Server;

[HarmonyPatch(typeof(ScpSpawner), nameof(ScpSpawner.SpawnScps))]
internal static class ScpAssignmentPatch
{
    private static readonly Random Random = new();

    private static IReadOnlyList<int[]> FindTeams(int limit, bool soloShy)
    {
        var pool = PlayerRoleLoader.AllRoles.Where(pair => pair.Value is ISpawnableScp).ToDictionary(pair => (int)pair.Key, pair => (ISpawnableScp)pair.Value);
        return RolePolicy.FindLargestTeams(limit, pool.Keys.ToArray(),
            (role, previous) => (soloShy && role == (int)RoleTypeId.Scp096) || pool[role].GetSpawnChance(previous.Select(r => (RoleTypeId)r).ToList()) > 0,
            ((int)RoleTypeId.Scp096, (int)RoleTypeId.Scp079));
    }

    internal static IReadOnlyDictionary<int, int> ChooseRoles(ReferenceHub[] chosen)
        => ChooseRoles(chosen, FindTeams(chosen.Length, false), true);

    private static IReadOnlyDictionary<int, int> ChooseRoles(ReferenceHub[] chosen, IReadOnlyList<int[]> teams, bool preferRoles)
    {
        var ballots = chosen.Select(hub =>
        {
            if (preferRoles && ScpSpawnPreferences.Preferences.TryGetValue(hub.connectionToClient.connectionId, out var value))
                return (IReadOnlyDictionary<int, int>)value.Preferences.ToDictionary(pair => (int)pair.Key, pair => pair.Value);
            return new Dictionary<int, int>();
        }).ToArray();

        return RolePolicy.Allocate(ballots, teams, Random);
    }

    private static bool Prefix(ref int targetScpNumber)
    {
        var plugin = ServerPlugin.Instance;
        if (plugin == null) return true;
        var mode = plugin.PerkRounds?.PrepareMode();
        if (mode == CommunityRoundMode.HideAndSeek)
        {
            if (plugin.HideAndSeek.Spawn(EventDirector.Participants.Where(p => RoleAssigner.CheckPlayer(p.ReferenceHub)).ToArray()))
                return false;
            mode = CommunityRoundMode.Plain;
        }
        if (mode == CommunityRoundMode.Escort)
        {
            plugin.Escort.Spawn(EventDirector.Participants.Where(p => RoleAssigner.CheckPlayer(p.ReferenceHub)).ToArray());
            return false;
        }
        var participants = EventDirector.Participants.Where(p => RoleAssigner.CheckPlayer(p.ReferenceHub)).ToArray();
        int willing = participants.Count(p => !ScpPlayerPicker.IsOptedOutOfScp(p.ReferenceHub));
        int requested = RolePolicy.ScpCount(participants.Length, willing);
        if (mode == CommunityRoundMode.Paravoz) requested = Math.Min(1, requested);
        if (requested == 0) return false;

        bool committed = false;
        try
        {
            bool preferRoles = plugin.Config.PreferredScpRoles;
            if (!preferRoles && requested == 1)
            {
                targetScpNumber = requested;
                return true;
            }

            var teams = FindTeams(requested, preferRoles && requested == 1 && plugin.PerkRounds?.RoundHasPerks == true);
            int count = teams[0].Length;
            if (count == 0) return false;

            targetScpNumber = Math.Min(targetScpNumber, count);
            var chosen = ScpPlayerPicker.ChoosePlayers(count).ToArray();
            if (chosen.Length != count || chosen.Any(ScpPlayerPicker.IsOptedOutOfScp))
                throw new InvalidOperationException("Native player selection did not produce the expected eligible participants.");

            var assignments = ChooseRoles(chosen, teams, preferRoles);
            committed = true;
            foreach (var assignment in assignments)
                chosen[assignment.Key].roleManager.ServerSetRole((RoleTypeId)assignment.Value, RoleChangeReason.RoundStart);
            Logger.Info($"[METHADRENALINE] Assigned {assignments.Count} SCP roles for {participants.Length} participants.");
            return false;
        }
        catch (Exception error)
        {
            Logger.Error($"[METHADRENALINE] Role assignment failed; vanilla fallback={!committed}: {error}");
            return !committed;
        }
    }
}

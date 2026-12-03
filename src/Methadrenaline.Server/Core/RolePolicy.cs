using System;
using System.Collections.Generic;
using System.Linq;

namespace Methadrenaline.Server.Core;

public static class RolePolicy
{
    public static int ScpCount(int participants, int willingPlayers)
        => Math.Min(Math.Max(0, willingPlayers), participants < 2 ? 0 : participants < 10 ? 1 : participants < 17 ? 2 : participants < 24 ? 3 : 4);

    public static IReadOnlyDictionary<int, int> Allocate(
        IReadOnlyList<IReadOnlyDictionary<int, int>> preferences,
        IReadOnlyList<int> roles,
        Random random,
        Func<int, IReadOnlyCollection<int>, bool>? allowed = null)
    {
        if (preferences.Count > 4) throw new ArgumentOutOfRangeException(nameof(preferences));
        var order = Enumerable.Range(0, preferences.Count).ToArray();
        for (int i = order.Length - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }

        var assignments = new Dictionary<int, int>();
        var used = new HashSet<int>();
        var candidates = roles.Distinct().ToArray();
        var teams = new List<int[]>();
        var lineup = new List<int>(order.Length);
        void CollectTeams()
        {
            if (lineup.Count == order.Length)
            {
                teams.Add(lineup.ToArray());
                return;
            }
            foreach (int role in candidates)
            {
                if (lineup.Contains(role) || allowed != null && !allowed(role, lineup)) continue;
                lineup.Add(role);
                CollectTeams();
                lineup.RemoveAt(lineup.Count - 1);
            }
        }

        CollectTeams();
        foreach (int index in order)
        {
            var available = teams.SelectMany(team => team).Distinct().Where(r => !used.Contains(r)).ToArray();
            if (available.Length == 0)
                throw new InvalidOperationException("No compatible SCP role remains.");

            int Score(int role) => preferences[index].TryGetValue(role, out int value) ? Math.Max(-5, Math.Min(5, value)) : 0;
            int best = available.Max(Score);
            var choices = available.Where(r => Score(r) == best).ToArray();
            int selected = choices[random.Next(choices.Length)];
            assignments.Add(index, selected);
            used.Add(selected);
            teams.RemoveAll(team => !team.Contains(selected));
        }
        return assignments;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace Methadrenaline.Server.Core;

public static class RolePolicy
{
    public const int MaxScps = 6;

    public static int ScpCount(int participants, int willingPlayers)
        => Math.Min(Math.Max(0, willingPlayers),
            participants < 2 ? 0 : participants < 7 ? 1 : participants < 10 ? 2 :
            participants < 16 ? 3 : participants < 25 ? 4 : participants < 30 ? 5 : MaxScps);

    public static IReadOnlyList<int[]> FindLargestTeams(
        int limit,
        IReadOnlyList<int> roles,
        Func<int, IReadOnlyCollection<int>, bool>? allowed,
        (int First, int Second)? pair = null)
    {
        var candidates = roles.Distinct().ToArray();
        int size = Math.Min(limit, candidates.Length);
        var teams = new List<int[]>();
        var lineup = new List<int>();
        int best = 0;
        bool pairAvailable = size > 1 && pair is { } rolesPair &&
            candidates.Contains(rolesPair.First) && candidates.Contains(rolesPair.Second);

        bool CanAdd(int role)
        {
            if (pairAvailable && pair is { } members &&
                ((role == members.First && (lineup.Count == 0 || lineup.Contains(members.Second))) ||
                 (role == members.Second && lineup.Contains(members.First))))
                return true;

            return allowed == null || allowed(role, lineup);
        }

        void CollectTeams()
        {
            if (lineup.Count < size)
            {
                foreach (int role in candidates)
                {
                    if (lineup.Contains(role) || !CanAdd(role)) continue;
                    lineup.Add(role);
                    CollectTeams();
                    lineup.RemoveAt(lineup.Count - 1);
                }
            }

            if (lineup.Count < best) return;
            if (lineup.Count > best)
            {
                teams.Clear();
                best = lineup.Count;
            }
            teams.Add(lineup.ToArray());
        }

        CollectTeams();
        return teams;
    }

    // Shuffle players before assigning their best available role. When two players
    // want the same role, either player has exactly the same chance to choose first.
    public static IReadOnlyDictionary<int, int> Allocate(
        IReadOnlyList<IReadOnlyDictionary<int, int>> preferences,
        IReadOnlyList<int[]> compatibleTeams,
        Random random)
    {
        if (compatibleTeams.Count == 0 || compatibleTeams[0].Length != preferences.Count)
            throw new InvalidOperationException("No compatible SCP team fits the selected players.");

        var order = Enumerable.Range(0, preferences.Count).ToArray();
        for (int i = order.Length - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }

        var assignments = new Dictionary<int, int>();
        var used = new HashSet<int>();
        var teams = compatibleTeams.ToList();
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

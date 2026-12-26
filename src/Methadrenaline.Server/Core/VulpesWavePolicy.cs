#if SCP_7019_AUTO_SPAWN
using System;
using System.Collections.Generic;

namespace Methadrenaline.Server.Core;

internal sealed class VulpesWavePolicy<T>(Func<T, bool> isCaptain, Func<bool> hasLivingStatue) where T : class
{
    private readonly HashSet<T> waiting = new();
    private T? candidate;
    private bool completed;

    internal void Prepare(IEnumerable<T> players)
    {
        candidate = null;
        waiting.Clear();
        if (!completed) waiting.UnionWith(players);
    }

    internal bool TryAssign(T player, out bool captain)
    {
        captain = false;
        if (!waiting.Remove(player)) return false;
        if (candidate == null || !isCaptain(candidate))
        {
            candidate = player;
            captain = true;
        }
        return true;
    }

    internal T? Finish(Func<int> roll)
    {
        waiting.Clear();
        var leader = candidate;
        candidate = null;
        if (leader == null || !isCaptain(leader)) return null;
        completed = true;
        return hasLivingStatue() && roll() < 50 ? leader : null;
    }

    internal void Reset()
    {
        completed = false;
        candidate = null;
        waiting.Clear();
    }
}
#endif

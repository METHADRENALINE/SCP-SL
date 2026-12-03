using System;

namespace Methadrenaline.Server.Core;

internal static class ScpUpgradeCost
{
    internal static int Next(int level, int humans, int scps)
    {
        if (level <= 0) return 1;
        int baseCost = Math.Max(2, (humans + 2) / 3);
        return baseCost + Math.Max(0, scps - 1) + (level >= 2 ? 1 : 0);
    }
}

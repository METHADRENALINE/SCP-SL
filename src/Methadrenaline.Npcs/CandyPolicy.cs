using System;

namespace Methadrenaline.Npcs;

internal static class CandyPolicy
{
    internal static int Target(int safeLimit, float intelligence, float curiosity, float caution, double risk)
    {
        if (safeLimit <= 0) return 0;
        if (intelligence < .15f && safeLimit == 2 && risk < .9f + .08f * curiosity - .05f * caution) return 3;
        return Math.Min(2, safeLimit);
    }

    internal static bool Interested(int target, float intelligence, float curiosity, bool crowded, double roll) =>
        target > 0 && roll < .55f + .26f * curiosity + .12f * intelligence +
            (target > 2 ? .18f : 0f) - (crowded ? .15f : 0f);
}

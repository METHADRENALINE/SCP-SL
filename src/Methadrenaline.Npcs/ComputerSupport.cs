using System;

namespace Methadrenaline.Npcs;

internal static class ComputerSupport
{
    internal static bool AcrossDoor(float observerDepth, float observerSide, float cueDepth, float cueSide,
        float height, float cueAge, bool sight)
    {
        if (cueAge < 0 || cueAge > (sight ? 5f : 2.8f) || Math.Abs(height) > 2.4f ||
            observerDepth * cueDepth >= 0f || Math.Abs(cueDepth) > (sight ? 7f : 10f)) return false;
        var crossing = (observerSide * cueDepth - cueSide * observerDepth) / (cueDepth - observerDepth);
        return Math.Abs(crossing) <= (sight ? 1.45f : 1.85f);
    }

    internal static bool Assist(bool pursuit, float intelligence, float curiosity, float roll) =>
        pursuit || roll < .32f + .27f * intelligence + .32f * curiosity;

    internal static bool AcceptPing(bool sameZone, bool human, bool activeHumanOrder, float boldness,
        float curiosity, float roll) =>
        sameZone && (human || !activeHumanOrder && roll < .51f + .22f * boldness + .23f * curiosity);
}

using System;

namespace Methadrenaline.Npcs;

internal static class StatueAim
{
    internal static float BlinkLimit(float normal, bool breakneck) => breakneck ? normal * 1.8f : normal;

    internal static bool CanSnapOnLanding(bool breakneck, float horizontalSquared, float height) =>
        !breakneck && horizontalSquared <= 1.66f && Math.Abs(height) < 2.2f;

    internal static bool LinedUp(float alignment, float rangeSquared) =>
        alignment > 0 && (1f - alignment * alignment) * Math.Min(rangeSquared, 64f) <= .16f;

    internal static bool AlongRoute(float routeLength, float progress, float lateralSquared) =>
        progress >= .4f && progress <= routeLength + .3f && lateralSquared <= .25f;

    internal static float LapseChance(float aimError, float intelligence, float reaction, float range)
    {
        float difficulty = Math.Min(1f, range / 8f);
        return .012f + aimError * .016f + (1f - intelligence) * .014f + reaction * difficulty * .09f;
    }

    internal static float LandingOffset(float aimError, float range, float chance, float roll, float scatter) =>
        roll < chance ? (scatter < 0 ? -1f : 1f) * (1.42f + .28f * Math.Abs(scatter)) :
        scatter * aimError * Math.Min(range, 8f) * .015f;
}

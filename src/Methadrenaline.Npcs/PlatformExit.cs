using System;

namespace Methadrenaline.Npcs;

internal static class PlatformExit
{
    internal const float Left = -2.625f, Right = 13.973f, Back = -18.459f, Front = -2.675f;
    internal const float Deck = 1.454f, Rail = -1.456f, RailHeight = .89f, Landing = -.6f;
    internal const float Takeoff = Front - .09f;

    internal static bool AboveDeck(float x, float z) =>
        x >= Left - .3f && x <= Right + .3f && z >= Back - .3f && z <= Front + .3f;

    internal static bool OnDeck(float x, float feet, float z) =>
        Math.Abs(feet - Deck) < .19f && AboveDeck(x, z);

    internal static bool OnRail(float x, float feet, float z) =>
        x >= Left && x <= Right && Math.Abs(z - Rail) < .32f && Math.Abs(feet - RailHeight) < .2f;

    internal static bool CanLand(JumpArc arc, float z, float feet, float rail, float floor, float radius,
        float skin, float dt, out float flight)
    {
        flight = 0f;
        return z >= Takeoff && z <= Front + .3f && Math.Abs(rail - RailHeight) < .1f && Math.Abs(floor) < .15f &&
            arc.ClearRail(feet - floor, feet - rail, Rail - z + .04f + radius + skin, Landing - z, dt, out flight);
    }

    internal static float LimitStep(float position, float move, float low, float high) =>
        move > 0f ? Math.Min(move, Math.Max(0f, high - position)) : Math.Max(move, Math.Min(0f, low - position));

    internal static bool Finished(bool grounded, bool airborne, float elapsed, float heightAboveFloor) =>
        elapsed > 1.5f || grounded && (heightAboveFloor < .25f || !airborne && elapsed > .16f && heightAboveFloor > 1.2f);
}

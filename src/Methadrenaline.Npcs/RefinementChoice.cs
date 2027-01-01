using System;

namespace Methadrenaline.Npcs;

internal static class RefinementChoice
{
    internal static bool NeedsClearance(bool escorting, bool wantsGate, bool wantsO5,
        bool checkpoint, bool gate, bool o5) =>
        !escorting && wantsO5 ? !o5 : !checkpoint || (escorting || wantsGate) && !gate;

    internal static float GearChance(bool spare, bool gun, bool escorting, bool likesRefining,
        float curiosity, float intelligence, float caution)
    {
        if (escorting && !spare) return 0f;
        float interest = .08f + .3f * curiosity + .32f * intelligence + (likesRefining ? .18f : 0f);
        if (!spare) interest *= (gun ? .6f : .85f) * (1f - .72f * caution);
        return Math.Min(.96f, escorting ? interest * .45f : interest);
    }

    internal static bool MayDetour(bool adjacent, bool likesRefining, bool escorting, bool missingAccess) =>
        adjacent || (escorting ? missingAccess : likesRefining);
}

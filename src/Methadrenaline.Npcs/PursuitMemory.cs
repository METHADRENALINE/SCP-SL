using System;

namespace Methadrenaline.Npcs;

internal struct PursuitMemory
{
    private float until, lastContact;

    internal bool Active(float now) => now < until;
    internal void Contact(float now, float intelligence, float caution)
    {
        lastContact = now;
        until = now + 3.8f + 1.8f * caution + 1.4f * intelligence;
    }

    internal bool Hear(float now, float distance, bool muffled)
    {
        if (!Active(now) || distance > (muffled ? 6f : 11f)) return false;
        until = Math.Max(until, Math.Min(now + 3.1f, lastContact + 9f));
        return true;
    }
}

internal static class RagePursuit
{
    internal static float Approach(float gap) => Math.Min(1f, Math.Max(0f, (gap - .8f) / .8f));

    internal static float MarkCost(float squareDistance, bool visible, bool pursuing) =>
        squareDistance * (visible ? .65f : 1f) * (pursuing ? .72f : 1f);
}

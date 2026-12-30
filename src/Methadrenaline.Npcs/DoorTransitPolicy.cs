using System;

namespace Methadrenaline.Npcs;

internal sealed class DoorTransitPolicy<T> where T : class
{
    private readonly (T? Passage, float At)[] crossings = new (T?, float)[8];
    private int cursor;

    internal void Reset()
    {
        Array.Clear(crossings, 0, crossings.Length);
        cursor = 0;
    }

    internal void Record(T passage, float now)
    {
        crossings[cursor] = (passage, now);
        cursor = (cursor + 1) % crossings.Length;
    }

    internal float RepeatCost(T passage, float now)
    {
        float cost = 0;
        foreach (var visit in crossings)
        {
            if (visit.Passage != passage) continue;
            float age = now - visit.At;
            if (age >= 0 && age < 42f) cost += 1f - age / 42f;
        }
        return cost <= 1f ? cost * 14f : 14f + (cost - 1f) * 30f;
    }
}

internal static class TransitRules
{
    internal static bool ContinueCrossing(float depth, bool opened, float aperture, bool bypass) =>
        depth >= .55f || bypass || opened && aperture >= .78f;

    internal static bool WaitAtAirlock(float now, float cycleUntil, float aperture) =>
        aperture > .02f || now < cycleUntil;

    internal static float ReturnChance(float instinct, float boldness, float risk, bool inDanger)
    {
        if (!inDanger && risk < .55f) return 0f;
        float danger = inDanger ? 1f : Math.Min(.82f, risk);
        return Math.Min(.97f, danger * (.5f + .5f * instinct - .28f * boldness));
    }
}

internal sealed class TeslaCrossing
{
    private float lastObservation = float.NegativeInfinity;
    private float pulseAt, holdUntil;
    private bool charging, deferred;

    internal void Reset()
    {
        lastObservation = float.NegativeInfinity;
        charging = deferred = false;
        holdUntil = 0;
    }

    internal bool Wait(float now, bool active, float windup, float cooldown, float timeToClear,
        float margin, float leaderGap, bool crowded)
    {
        if (now - lastObservation > .6f) Reset();
        lastObservation = now;
        if (!active)
        {
            charging = false;
            return now < holdUntil;
        }
        float cycle = Math.Max(.7f, windup + cooldown);
        if (!charging)
        {
            pulseAt = now + windup;
            charging = true;
        }
        else if (now >= pulseAt + cycle) pulseAt += cycle;
        if (now < pulseAt + .26f + margin * .5f || now < holdUntil) return true;
        if (deferred) return pulseAt + cycle - now < Math.Min(.5f, timeToClear);
        float allowance = margin + Math.Min(.45f, leaderGap * .05f);
        if (!crowded && pulseAt + cycle - now >= timeToClear + allowance) return false;
        deferred = true;
        holdUntil = pulseAt + cycle + .26f;
        return true;
    }
}

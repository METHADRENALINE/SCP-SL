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
    internal static bool CanBoard(bool ready, bool atDoor, bool opening, float aperture) =>
        ready && atDoor && opening && aperture >= .96f;

    internal static bool HoldAtLanding(float horizontalSquared, float height) =>
        horizontalSquared < 2f && Math.Abs(height) < 1.8f;

    internal static bool WaitForArrival(bool arrivingHere, bool reachable, float standDistanceSquared) =>
        arrivingHere || reachable && standDistanceSquared < 1.25f;

    internal static bool LeftApproach(bool inRoute, float distanceSquared) =>
        !inRoute && distanceSquared > 16f;

    internal static bool NewApproach(float elapsed, float bestGap, float gap) =>
        elapsed > 1.25f || gap + .6f < bestGap;

    internal static bool InPhaseLane(float depth, float sideSquared) =>
        depth is >= -1.85f and < 1.1f && sideSquared < .58f;

    internal static bool BackThroughDoor(float doorDistanceSquared, float projectedDistance) =>
        doorDistanceSquared is > .04f and < 49f && projectedDistance > doorDistanceSquared;

    internal static float SearchExtension(float repeatCost) => Math.Min(7f, Math.Max(0f, (repeatCost - 14f) * .5f));

    internal static bool LeaveLight(double remaining, bool knowsDeadline, float caution, float intelligence) =>
        knowsDeadline && remaining <= 75f + 32f * caution + 25f * intelligence;

    internal static bool InsideCell(float depth, float sideSquared, float height) =>
        depth is >= .15f and <= 4.7f && sideSquared <= 3.1f && Math.Abs(height) <= 1.8f;

    internal static bool OnSightline(float ahead, float limit, float sideSquared, float height) =>
        ahead > 0f && ahead < limit && sideSquared <= 1.44f && Math.Abs(height) <= 2.3f;

    internal static float RetreatDelay(float caution, float boldness, float repeatCost, float variation) =>
        7f + 6f * caution - 2f * boldness + Math.Min(14f, repeatCost * .4f) + 4f * variation;

    internal static bool ContinueCrossing(float depth, bool opened, float aperture, bool bypass) =>
        depth >= .55f || bypass || opened && aperture >= .78f;

    internal static bool ClearedDoor(float depth, bool crossing, float remaining) =>
        depth >= 1.65f || crossing && remaining <= 4f && depth >= .75f;

    internal static bool DriftingIntoLift(float depth, float sideSquared, float forward) =>
        forward > 0f && depth is >= -1.15f and < .75f && sideSquared < 2.25f;

    internal static float ReturnChance(float instinct, float boldness, float risk, bool inDanger)
    {
        if (!inDanger && risk < .55f) return 0f;
        float danger = inDanger ? 1f : Math.Min(.82f, risk);
        return Math.Min(.97f, danger * (.5f + .5f * instinct - .28f * boldness));
    }
}

internal sealed class AirlockCycle
{
    private float until;

    internal void Reserve(int linkedRooms, float end)
    {
        if (linkedRooms == 1) until = Math.Max(until, end);
    }

    internal bool Wait(int linkedRooms, float now, float aperture) =>
        linkedRooms == 1 && (aperture > .02f || now < until);
}

internal struct ThresholdApproach
{
    private bool tracking;
    private float furthest, progressAt, lane;
    private int retries;

    internal bool Blocked => retries >= 5;

    internal (float Depth, float Lane) Aim(float depth, float lateral, float clear, float bias, float now)
    {
        if (!tracking || depth > furthest + .12f)
        {
            tracking = true;
            furthest = depth;
            progressAt = now;
            retries = 0;
        }
        else if (now - progressAt >= .55f)
        {
            progressAt = now;
            retries++;
            if (retries == 1) lane = (Math.Abs(lateral) > .1f ? -Math.Sign(lateral) : Math.Sign(bias)) * .28f;
            else lane = -lane;
        }
        if (depth < .1f && Math.Abs(lateral - lane) > (retries > 0 ? .26f : .4f))
            return (Math.Max(depth, -.72f), lane);
        return (clear, lane);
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

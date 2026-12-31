using System;

namespace Methadrenaline.Npcs;

internal sealed class SurfacePatrol
{
    internal static readonly TrailPoint[] Landmarks =
    [
        new(-8f, .95f, 0), new(9f, .95f, 0),
        new(10.8f, -2.5f, -22f), new(26f, .95f, -30.2f), new(20f, -8f, -35f),
        new(-12.6f, -8.4f, -45.1f), new(29.95f, -8.12f, -33.7f), new(51f, -8.4f, -40f),
        new(64f, -4.3f, -35f), new(80f, -8.4f, -38f),
        new(87.2f, -4.3f, -36.4f), new(117f, -4.7f, -46f),
        new(139f, -4.5f, -59f), new(136f, -4.3f, -29f), new(124f, -11f, 22f)
    ];

    private readonly float[] checkedAt = new float[Landmarks.Length];
    private readonly float[] retryAt = new float[Landmarks.Length];
    private float started, best, progressUntil, lastCheck, stepsAfter, listeningUntil;
    internal int Active { get; private set; } = -1;

    private static bool UpperLane(TrailPoint p) =>
        p.X is > 55f and < 106f && p.Y > -5.8f && p.Z is > -37.7f and < -24f;

    internal static int RampDirection(TrailPoint here, TrailPoint end)
    {
        bool upper = UpperLane(here);
        if (upper == UpperLane(end)) return 0;
        if (upper && end.X > 105f) return 0;
        return upper ? -1 : 1;
    }

    internal static bool GateBDrop(TrailPoint here, TrailPoint end, bool canJump, bool escorting) =>
        canJump && !escorting && UpperLane(here) && end.X < 54f && end.Y < -6f;

    internal static bool LandingReachable(float drop, float gap, float speed, float jump, float gravity,
        out float flight, out float impact)
    {
        flight = impact = 0;
        if (drop is < 3.5f or > 4.45f || jump <= 0 || gravity <= 0) return false;
        impact = (float)Math.Sqrt(jump * jump + 2f * gravity * drop);
        flight = (jump + impact) / gravity;
        return flight <= 1.25f && speed * flight >= gap - .55f;
    }

    internal static float Distance(TrailPoint here, TrailPoint end)
    {
        if (RampDirection(here, end) == 0) return here.Distance(end);
        var junction = new TrailPoint(105.4f, -4.3f, -36.4f);
        return here.Distance(junction) + junction.Distance(end);
    }

    internal void Reset()
    {
        Array.Clear(checkedAt, 0, checkedAt.Length);
        Array.Clear(retryAt, 0, retryAt.Length);
        started = stepsAfter = listeningUntil = 0;
        Active = -1;
    }

    internal int Choose(TrailPoint here, float now, float curiosity, float boldness, Random random)
    {
        if (Active >= 0) return Active;
        if (started == 0) started = now;
        float highest = float.NegativeInfinity;
        for (int i = 0; i < Landmarks.Length; i++)
        {
            if (retryAt[i] > now) continue;
            var point = Landmarks[i];
            float distance = here.Distance(point);
            if (distance < 4f) continue;
            float age = now - (checkedAt[i] == 0 ? started - 22f : checkedAt[i]);
            float crossing = (here.X < 51f) != (point.X < 51f) ? 6f + 8f * boldness : 0f;
            float score = age + crossing - distance * (.22f - .11f * curiosity)
                + (float)random.NextDouble() * (12f + 12f * curiosity);
            if (score <= highest) continue;
            highest = score;
            Active = i;
        }
        best = float.PositiveInfinity;
        lastCheck = now;
        return Active;
    }

    internal bool Continue(float distance, float now)
    {
        if (Active < 0) return false;
        if (distance < 2.2f)
        {
            checkedAt[Active] = now;
            Active = -1;
            return false;
        }
        if (now - lastCheck > 1.5f) progressUntil += now - lastCheck;
        if (distance + 1f < best)
        {
            best = distance;
            progressUntil = now + 13f;
        }
        lastCheck = now;
        if (now < progressUntil) return true;
        Block(now);
        return false;
    }

    internal void Block(float now)
    {
        if (Active < 0) return;
        checkedAt[Active] = now;
        retryAt[Active] = now + 30f;
        Active = -1;
    }

    internal bool InvestigateSteps(float now, float expires, float curiosity)
    {
        if (expires == listeningUntil) return true;
        if (now < stepsAfter) return false;
        listeningUntil = expires;
        stepsAfter = now + 12f - curiosity * 5f;
        return true;
    }
}

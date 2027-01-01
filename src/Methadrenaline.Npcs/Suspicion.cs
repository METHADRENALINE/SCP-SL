using System;

namespace Methadrenaline.Npcs;

internal sealed class Suspicion
{
    internal enum Response { None, Watch, Withdraw, Cover, Detain, Engage }

    internal readonly int Life;
    internal bool Confirmed { get; private set; }
    internal float WarnAfter { get; set; }
    internal Response Reaction { get; set; }
    internal bool Armed { get; set; }
    internal bool Stray { get; private set; }
    private float evidence, lastWeight, doubt, lastUpdate, defendUntil, lastStrike, aimedAt = -10f, aimAfter;
    private int victim, hits, kills, frame = -1;
    private bool lethal;

    internal Suspicion(int life) => Life = life;

    private void Decay(float now)
    {
        float elapsed = Math.Max(0, now - lastUpdate);
        doubt = Math.Max(0, doubt - .006f * elapsed);
        evidence = Math.Max(0, evidence - .008f * elapsed);
        lastUpdate = now;
    }

    internal float Score(float now)
    {
        if (Confirmed) return 1f;
        Decay(now);
        return Math.Min(1f, evidence + doubt);
    }

    internal void Hint(float now, float amount)
    {
        Decay(now);
        doubt = Math.Min(.5f, doubt + amount);
    }

    internal bool Aimed(float now)
    {
        if (now < aimAfter) return false;
        float gap = now - aimedAt;
        aimedAt = now;
        if (gap < .3f || gap > 1.15f) return false;
        aimAfter = now + 9f;
        Hint(now, .15f);
        return true;
    }

    internal bool Provoked(int attackerLife, float now) =>
        Confirmed || frame >= 0 && now - lastStrike < 9f && (victim == attackerLife || !Stray && CanAccuse(now));

    internal bool Assault(int targetLife, float now, int tick, bool direct, bool crossfire, bool killed, bool armed,
        bool singleReply = false)
    {
        bool sameShot = frame == tick && victim == targetLife;
        if (sameShot && (!killed || lethal)) return false;
        Decay(now);
        if (now - lastStrike > 6f) hits = 0;
        frame = tick;
        victim = targetLife;
        lethal = killed;
        if (sameShot) crossfire = Stray;
        Stray = crossfire;
        lastStrike = now;
        if (crossfire)
        {
            Hint(now, killed ? (sameShot ? .25f : .32f) : .07f);
            return true;
        }
        if (!sameShot) hits++;
        if (direct && (!singleReply || hits > 1)) defendUntil = now + 6f;
        if (killed) kills++;
        float weight = killed ? (armed ? .82f : 1f) : direct ? .5f : .43f;
        evidence += sameShot ? weight - lastWeight : weight;
        lastWeight = weight;
        Confirmed |= kills >= 2 || killed && !armed || hits >= 3 || killed && hits >= 2;
        return true;
    }

    internal bool CanAccuse(float now) => Confirmed || now < defendUntil || Score(now) >= .64f && evidence >= .54f;

    internal Response Decide(float now, float boldness, float caution, float trust, bool armed, bool arrest)
    {
        float score = Score(now);
        if (now < defendUntil) return Response.Engage;
        if (Confirmed || evidence >= .54f && score >= .81f + .16f * trust - .14f * boldness)
        {
            if (!armed && arrest && hits < 3 && kills < 2) return Response.Detain;
            return Response.Engage;
        }
        if (score < .1f + .1f * trust - .04f * caution) return Response.None;
        if (score < .28f + .11f * trust - .08f * caution) return Response.Watch;
        if (evidence >= .65f && !armed && arrest) return Response.Detain;
        return caution > boldness ? Response.Withdraw : Response.Cover;
    }
}

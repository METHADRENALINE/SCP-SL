using System;

namespace Methadrenaline.Npcs;

internal enum CryResponse { None, Alert, Panic, AvoidFace }

internal sealed class CryMemory
{
    internal const float Radius = 30f;
    private readonly Random random;
    private readonly float intelligence, instinct, boldness;
    private float experience, quietAt, fleeUntil, reassessAt, nearUntil;
    private bool confirmed, lookingDown;
    private int reportedScps = -1;
    private bool identified;
    private double lastLiveSighting = double.NegativeInfinity;
    private float attackAt, nextBearing;

    internal CryResponse Response { get; private set; }
    internal bool Remembered { get; private set; }
    internal bool Hunting { get; private set; }
    internal bool Terminated { get; private set; }
    internal float PitchLimit { get; private set; }
    internal bool Careful => Response == CryResponse.AvoidFace || Response == CryResponse.None && lookingDown;
    internal bool Nearby(float now) => now < nearUntil;
    internal bool Fleeing(float now) => now < fleeUntil;

    internal float LimitPitch(float now, float pitch, bool needsAim)
    {
        if (!Careful || needsAim && !Fleeing(now) && !Nearby(now)) return pitch;
        return Math.Min(pitch, PitchLimit);
    }

    internal CryMemory(Random random, float intelligence, float instinct, float boldness)
    {
        this.random = random;
        this.intelligence = intelligence;
        this.instinct = instinct;
        this.boldness = boldness;
    }

    private float Roll() => (float)random.NextDouble();

    internal static int AnnouncedCount(string? message)
    {
        if (string.IsNullOrEmpty(message)) return -1;
        var words = message!.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            if (words[i] == "NOSCPSLEFT") return 0;
            if (i + 2 < words.Length && words[i] is "AWAITINGRECONTAINMENT" or "XMAS_HASENTERED" &&
                words[i + 2] is "SCPSUBJECT" or "SCPSUBJECTS" or "XMAS_SCPSUBJECTS" &&
                int.TryParse(words[i + 1], out int count) && count >= 0) return count;
        }
        return -1;
    }

    internal void HeardCount(int count)
    {
        reportedScps = count;
        if (count <= 0) identified = false;
        if (count != 1) StandDown();
    }

    internal void HeardTermination(bool shy)
    {
        if (reportedScps > 0) reportedScps--;
        if (shy) ConfirmDeath();
        else if (reportedScps != 1) StandDown();
    }

    internal bool CanLearnFromBody(double createdAt) => !Terminated && createdAt > lastLiveSighting;

    internal void ConfirmDeath()
    {
        StandDown();
        Terminated = true;
        ClearCaution();
    }

    internal void SawShy(double observedAt)
    {
        lastLiveSighting = observedAt;
        Terminated = false;
        identified = true;
        Confirm();
    }

    internal bool BeginHunt(float now, bool detonated, bool onlyShy)
    {
        if (!detonated || !onlyShy || !identified || reportedScps != 1)
        {
            StandDown();
            return false;
        }
        if (Hunting) return false;
        if (attackAt == 0)
        {
            float hesitation = 1f - boldness;
            attackAt = now + .7f + 20f * hesitation * hesitation + 2.4f * instinct +
                3f * Math.Max(0f, experience) + (1f + 2f * hesitation) * Roll();
        }
        if (now < attackAt) return false;
        Hunting = true;
        quietAt = fleeUntil = reassessAt = nearUntil = nextBearing = 0;
        confirmed = lookingDown = false;
        PitchLimit = 0;
        Response = CryResponse.Alert;
        return true;
    }

    private void StandDown()
    {
        attackAt = 0;
        if (!Hunting) return;
        Hunting = false;
        Response = CryResponse.None;
        confirmed = false;
    }

    internal bool Hear(float now, float distance, float range = Radius)
    {
        if (Terminated || range <= 0f || distance > range) return false;
        if (Hunting)
        {
            if (now < nextBearing) return false;
            nextBearing = now + 2f + 1.5f * Roll();
            return true;
        }
        Update(now);
        bool first = Response == CryResponse.None;
        bool close = distance < 15f;
        bool approaching = close && !Nearby(now);
        bool stillClose = close && Response == CryResponse.AvoidFace && now >= fleeUntil + 1.5f;
        if (close) nearUntil = now + 3f;
        quietAt = now + 5f;
        if (!first && !approaching && !stillClose) return false;
        float proximity = 1f - distance / range;
        if (first)
        {
            float caution = .04f + .46f * instinct + .29f * intelligence + .13f * proximity +
                experience + (Remembered ? .25f : 0f);
            if (Roll() < Math.Max(.04f, Math.Min(.97f, caution)))
            {
                Response = CryResponse.AvoidFace;
                if (!Remembered) Remembered = Roll() < .72f + .23f * intelligence;
            }
            else Response = Roll() < .86f - .8f * boldness + .1f * proximity ? CryResponse.Panic : CryResponse.Alert;
        }

        if (Response != CryResponse.Alert)
        {
            fleeUntil = now + 1.2f + 2.4f * (1f - boldness) + proximity + Roll() * 1.6f;
            if (Response == CryResponse.AvoidFace) PitchLimit = (close ? -81f : -68f) - Roll() * 6f;
        }
        return true;
    }

    internal void Confirm() => confirmed = Response != CryResponse.None;

    internal void WitnessKill(double observedAt)
    {
        SawShy(observedAt);
        experience = Math.Min(.38f, experience + .16f);
    }

    internal void SurvivedRage()
    {
        Confirm();
        experience = Math.Min(.38f, experience + .24f);
    }

    internal void Update(float now)
    {
        if (Hunting) return;
        if (Response != CryResponse.None && now >= quietAt)
        {
            if (!confirmed) experience = Math.Max(-.2f, experience - .048f * (1f - .55f * instinct));
            else if (Response == CryResponse.AvoidFace) experience = Math.Min(.38f, experience + .06f);
            Response = CryResponse.None;
            fleeUntil = 0;
            confirmed = false;
            reassessAt = 0;
        }
        if (now < reassessAt || Nearby(now) || Fleeing(now)) return;
        if (Response == CryResponse.None && Remembered)
            lookingDown = Roll() < Math.Min(.93f, .62f + .2f * instinct + .35f * experience);
        else if (Response != CryResponse.AvoidFace) return;
        reassessAt = now + (Careful ? 2f + Roll() * 4f : 1f + Roll() * 1.6f);
        if (Careful) PitchLimit = -49f - Roll() * 13f;
    }

    internal void ResetLife()
    {
        HeardCount(-1);
        ClearResponse();
    }

    private void ClearResponse()
    {
        Response = CryResponse.None;
        quietAt = fleeUntil = reassessAt = nearUntil = nextBearing = PitchLimit = 0;
        confirmed = lookingDown = false;
    }

    private void ClearCaution()
    {
        ClearResponse();
        experience = 0;
        identified = Remembered = false;
    }

    internal void ResetRound()
    {
        HeardCount(-1);
        lastLiveSighting = double.NegativeInfinity;
        Terminated = false;
        ClearCaution();
    }
}

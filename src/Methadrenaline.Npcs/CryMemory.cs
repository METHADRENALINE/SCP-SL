using System;

namespace Methadrenaline.Npcs;

internal enum CryResponse { None, Alert, Panic, AvoidFace }

internal sealed class CryMemory
{
    internal const float Radius = 65f;
    private readonly Random random;
    private readonly float intelligence, instinct, boldness;
    private float experience, quietAt, fleeUntil, reassessAt, nearUntil;
    private bool confirmed, lookingDown;

    internal CryResponse Response { get; private set; }
    internal bool Remembered { get; private set; }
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

    internal bool Hear(float now, float distance)
    {
        if (distance > Radius) return false;
        Update(now);
        bool first = Response == CryResponse.None;
        bool close = distance < 15f;
        bool approaching = close && !Nearby(now);
        bool stillClose = close && Response == CryResponse.AvoidFace && now >= fleeUntil + 1.5f;
        if (close) nearUntil = now + 3f;
        quietAt = now + 5f;
        if (!first && !approaching && !stillClose) return false;
        float proximity = 1f - distance / Radius;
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

    internal void WitnessKill()
    {
        Confirm();
        experience = Math.Min(.38f, experience + .16f);
    }

    internal void SurvivedRage()
    {
        Confirm();
        experience = Math.Min(.38f, experience + .24f);
    }

    internal void Update(float now)
    {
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
        Response = CryResponse.None;
        quietAt = fleeUntil = reassessAt = nearUntil = 0;
        confirmed = lookingDown = false;
    }

    internal void ResetRound()
    {
        ResetLife();
        experience = 0;
        Remembered = false;
    }
}

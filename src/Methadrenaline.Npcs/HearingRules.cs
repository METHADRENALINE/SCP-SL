using System;

namespace Methadrenaline.Npcs;

internal enum Footfall { Unknown, Human, Chaos, Doctor, OldMan, Statue, Dog }

internal enum SoundResponse { Listen, Ignore, Inspect, Ready, Retreat, Sneak }

internal struct DogCaution
{
    private float decisionUntil, dangerUntil;
    private bool quiet;

    internal bool Decided(float now) => now < decisionUntil;
    internal bool Quiet(float now) => quiet && Decided(now);
    internal bool Threatened(float now) => now < dangerUntil;

    internal void Alarm(float now)
    {
        dangerUntil = now + 3.5f;
        decisionUntil = 0;
        quiet = false;
    }

    internal bool Consider(float now, bool armed, float caution, float intelligence,
        float boldness, float roll, float duration)
    {
        if (Threatened(now)) return false;
        if (now >= decisionUntil)
        {
            float chance = .4f + .38f * caution + .23f * intelligence - .18f * boldness - (armed ? .14f : 0f);
            quiet = roll < Math.Min(.94f, chance);
            decisionUntil = now + duration;
        }
        return quiet;
    }
}

internal static class HearingRules
{
    internal const float DogRange = 30f;
    internal const float DogContact = 1.5f;
    internal const float DogContactSquared = DogContact * DogContact;

    internal static float Range(float radius, float sensitivity) =>
        radius <= 0f ? 0f : radius + Math.Min(6f, radius * .2f) * sensitivity;

    internal static float Recognition(Footfall sound, float skill, float practice, float fraction, bool muffled)
    {
        if (sound == Footfall.Unknown) return 0f;
        float distinct = sound switch
        {
            Footfall.Statue or Footfall.OldMan => .18f,
            Footfall.Doctor or Footfall.Dog => .12f,
            Footfall.Human => .06f,
            _ => 0f
        };
        return Math.Min(.97f, Math.Max(.05f, skill + distinct + practice - .22f * fraction - (muffled ? .16f : 0f)));
    }

    internal static SoundResponse Respond(Footfall sound, bool armed, bool alliedWithChaos, float distance,
        float instinct, float courage, float curiosity, float roll)
    {
        if (sound == Footfall.Human)
        {
            if (armed && roll < .35f * instinct) return SoundResponse.Ready;
            return roll > 1f - .4f * curiosity ? SoundResponse.Inspect : SoundResponse.Listen;
        }
        if (sound == Footfall.Chaos && alliedWithChaos)
            return roll < .24f * curiosity ? SoundResponse.Inspect : SoundResponse.Ignore;
        if (sound is Footfall.Doctor or Footfall.OldMan or Footfall.Statue or Footfall.Chaos)
        {
            float risk = .18f + .32f * instinct + (armed ? -.2f : .26f) - .24f * courage +
                (distance < 9f ? .24f : 0f) + (sound == Footfall.OldMan ? .1f : 0f);
            if (roll < risk) return SoundResponse.Retreat;
            if (armed && roll < .93f - .28f * courage) return SoundResponse.Ready;
            if (sound == Footfall.Statue) return SoundResponse.Listen;
            return armed && roll > 1f - .35f * curiosity ? SoundResponse.Inspect : SoundResponse.Listen;
        }
        return SoundResponse.Listen;
    }

    internal static float StepRadius(float range, bool sneaking, int silentWalk)
        => sneaking ? 0f : range * Math.Max(0f, 1f - .1f * silentWalk);

    internal static float Notice(float distance, float range, bool muffled, bool loud, bool humanActivity,
        float curiosity, float intelligence, float instinct)
    {
        if (range <= 0f || distance >= range) return 0f;
        float proximity = 1f - distance / range;
        float chance = .08f + .23f * curiosity + .12f * intelligence + .11f * instinct +
            .35f * proximity + (loud ? .28f : 0f) + (humanActivity ? .22f : 0f);
        if (muffled) chance *= .66f + .24f * proximity;
        return Math.Min(.98f, chance * Math.Min(1f, 4f * proximity));
    }

    internal static float Investigate(bool humanActivity, bool scp, float distance, float curiosity,
        float boldness, float instinct)
    {
        float confidence = scp ? .12f + (humanActivity ? .29f : 0f) : -.16f * instinct;
        float chance = .12f + .31f * curiosity + .24f * boldness + confidence;
        return Math.Min(.97f, Math.Max(.03f, chance) * Math.Min(1f, 15f / Math.Max(1f, distance)));
    }
}

using System;

namespace Methadrenaline.Npcs;

internal static class PerceptionRules
{
    internal static bool RecognizesRoom(float distanceSquared, float height, float facing, bool visible,
        bool open, bool glass, bool signed) =>
        distanceSquared <= 9f && Math.Abs(height) < 2.3f && facing >= .46f && visible && (open || glass || signed);

    internal static bool Hidden106(bool stalking, bool descending, bool hidden, float depth) =>
        stalking || descending || hidden || depth > .1f;

    internal static float RoomInterest(bool deadEnd, float chance, float curiosity, float intelligence,
        float preference, bool searched)
    {
        float expectation = chance * (.58f + .42f * intelligence) + curiosity * .18f;
        if (searched) expectation *= .18f;
        float value = expectation - preference * .32f;
        return value * 24f - (deadEnd ? 10f - curiosity * 4f : 0f);
    }

    internal static float BearingError(float distance, float intelligence, bool muffled) =>
        Math.Min(11f, (.7f + distance * (.12f - .055f * intelligence)) * (muffled ? 1.8f : 1f));

    internal static float ChaseDuration(float boldness, float intelligence, float curiosity, float roll) =>
        6f + 2.5f * boldness + 2f * intelligence + 1.5f * curiosity + 2f * roll;

    internal static float QuarryWeight(float boldness, float intelligence, float caution, float roll) =>
        roll < .01f + .02f * (1f - intelligence) + .015f * caution
            ? .72f : .09f + .09f * (1f - boldness) + .06f * (1f - intelligence);

    internal static bool PreferChallenger(float score, float lastDistanceSquared, float age, float weight)
    {
        if (age >= 2.5f) return true;
        float uncertainty = Math.Max(0, age - .45f) * 4f;
        return score < Math.Max(4f, lastDistanceSquared * weight + uncertainty * uncertainty);
    }

    internal static bool MatchesTrail(float seconds, float distanceSquared, float height, float intelligence)
    {
        float reach = Math.Min(10f, 2.5f + seconds * 7f + intelligence);
        return seconds >= 0 && seconds <= 2.5f && Math.Abs(height) < 3.5f && distanceSquared <= reach * reach;
    }

    internal static bool AnswerHit(int verifiedHits, bool immediateThreat, float boldness, float sinceReaction) =>
        verifiedHits > 0 && sinceReaction >= 0 && (!immediateThreat || verifiedHits >= (boldness > .65f ? 2 : 3));

    internal static float ReprisalRisk(bool armed, bool facing, float caution, float intelligence, bool learned) =>
        Math.Min(.96f, .07f + .26f * caution + .18f * intelligence + (armed ? .17f : 0f) +
            (armed && facing ? .21f : 0f) + (learned ? .25f : 0f));

    internal static float Pursuit(float seenAge, float cryAge, float liftAge, float intelligence)
    {
        float seen = Math.Max(0, 1f - seenAge / 25f);
        float cry = Math.Max(0, 1f - cryAge / 14f);
        float lift = Math.Max(0, 1f - liftAge / 12f);
        return Math.Min(.96f, .43f * seen + .47f * cry + lift * (.07f + (.22f + .16f * intelligence) * Math.Max(cry, seen)));
    }
}

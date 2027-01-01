using System;

namespace Methadrenaline.Npcs;

internal static class LanternRules
{
    internal static float Chance(float intelligence, float caution, float preference, bool scp, bool pursued) =>
        !scp && !pursued ? 0f : Math.Min(.96f, .22f + .38f * intelligence + .16f * caution +
            .11f * preference + (scp ? .1f : 0f) + (pursued ? .12f : 0f));

    internal static bool CanContain(float depth, float closingSpeed, float secondsToImpact) =>
        depth > .85f + Math.Max(0f, closingSpeed) * (secondsToImpact + .16f);

    internal static bool TryPitch(float distance, float height, float speed, float upwards, float gravity,
        out float pitch)
    {
        pitch = 0f;
        if (distance < 1f || speed < 8.5f) return false;
        float low = -.95f, high = .68f;
        for (int i = 0; i < 12; i++)
        {
            pitch = (low + high) * .5f;
            float sin = (float)Math.Sin(pitch), cos = (float)Math.Cos(pitch);
            float lift = upwards * (1f - Math.Abs(sin));
            float horizontal = speed * (cos - sin * lift);
            if (horizontal <= .1f) return false;
            float time = distance / horizontal;
            float y = speed * (sin + cos * lift) * time - .5f * gravity * time * time;
            if (Math.Abs(y - height) < .02f) return true;
            if (y < height) low = pitch;
            else high = pitch;
        }
        return false;
    }
}

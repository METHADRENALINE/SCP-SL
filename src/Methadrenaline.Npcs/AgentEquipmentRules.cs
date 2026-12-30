using System;

namespace Methadrenaline.Npcs;

internal static class AgentEquipmentRules
{
    internal static float GunScore(float strength, bool loaded, bool spare, bool regenerates, bool held,
        bool perk, bool close, bool prefersClose, float preference)
    {
        if (!loaded && !spare) return 0;
        float score = strength + preference + (held ? 2f : 0f) + (perk ? 4f : 0f);
        if (close == prefersClose) score += 2f;
        if (regenerates) score += 2f;
        return Math.Max(1f, score - (loaded ? 0f : 11f));
    }

    internal static bool SafeLine(float distance, float projection, float lateralSquared, float caution, bool piercing)
    {
        if (projection <= 0f || projection > distance + (piercing ? 12f : .45f)) return true;
        float margin = .36f + .18f * caution + Math.Min(.42f, projection * .015f);
        return lateralSquared > margin * margin;
    }

    internal static float MicroRange(float boldness, float healthRatio, bool charging) =>
        6.5f + 4f * boldness + 3f * healthRatio + (charging ? 2f : 0f);

    internal static bool ChargeMicro(float range, float energy, float health, float intelligence, float preference) =>
        range > 6f && energy >= .3f && health > .45f && preference < .18f + .37f * intelligence + .2f * health;

    internal static float GrenadeChance(float boldness, float selfPreservation, bool close, bool trained, bool dangerous) =>
        Math.Min(.95f, .09f + .33f * boldness + (trained ? .3f : 0f) + (dangerous ? .17f : 0f)) *
        (close ? 1f - .8f * selfPreservation : 1f);
}

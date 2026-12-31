using System;

namespace Methadrenaline.Npcs;

internal static class AgentEquipmentRules
{
    internal static float MicroInterest(float curiosity, float boldness, float caution, bool seeksWeapon,
        bool wounded, bool escaping) =>
        Math.Min(.98f, .8f + .11f * curiosity + .08f * boldness + (seeksWeapon ? .05f : 0f)
            - (wounded ? .24f * caution : 0f) - (escaping ? .1f * caution : 0f));

    internal static float DisplayInterest(float curiosity, float preference, bool needsGun, bool passing) =>
        Math.Min(.97f, .56f + .2f * curiosity + .18f * preference + (needsGun ? .19f : 0f) - (passing ? .12f : 0f));

    internal static bool InspectingDisplay(float now, float until, float distanceToShelfSquared, float weaponOffsetSquared) =>
        now < until && distanceToShelfSquared < 9f && weaponOffsetSquared < 1f;

    internal static float CabinetInterest(float curiosity, float boldness, bool armament, bool needsGun,
        bool lowAmmo, bool full, bool passing)
    {
        float chance = .33f + .46f * curiosity - (full ? .21f : 0f) - (passing ? .26f : 0f);
        if (armament) chance += .15f * boldness + (needsGun ? .39f : lowAmmo ? .23f : -.22f);
        return Math.Min(.96f, Math.Max(.04f, chance));
    }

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

    internal static float BladeChance(float meters, bool outnumbered, bool ready, bool loaded, bool held,
        float health, float boldness, float caution, float intelligence, float preference)
    {
        if (outnumbered || meters > (held ? 4.3f : 3.6f)) return 0f;
        float chance = .29f + .25f * boldness + .22f * preference - .18f * caution;
        if (ready) chance += .15f + .17f * intelligence;
        if (!loaded) chance += .19f;
        if (held) chance += .16f;
        if (meters > 2.45f) chance -= .13f;
        if (health < .45f) chance -= .19f * caution;
        return Math.Min(.95f, Math.Max(.04f, chance));
    }

    internal static float HatChance(float health, bool outnumbered, bool exposed, float caution, float preference) =>
        Math.Min(.96f, .15f + .35f * caution + .18f * preference + (health < .4f ? .3f : 0f)
            + (outnumbered ? .16f : 0f) + (exposed ? .11f : 0f));
}

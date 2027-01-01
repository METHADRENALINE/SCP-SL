using System;
using System.Collections.Generic;

namespace Methadrenaline.Npcs;

internal enum PerkTier { Common, Uncommon, Rare, Epic, Legendary, Mythic, Secret }

internal sealed class PerkPreference
{
    private readonly Dictionary<ushort, double> interest = new();
    private readonly Random random;
    private readonly float curiosity, intelligence;
    internal bool Selective { get; }

    internal PerkPreference(Random random, float intelligence, float curiosity)
    {
        this.random = random;
        this.curiosity = curiosity;
        this.intelligence = intelligence;
        Selective = random.NextDouble() < .18 + .24 * intelligence;
    }

    internal float Score(ushort serial, PerkTier tier, int freeSlots, bool expands, bool useful)
    {
        if (freeSlots <= 0 && !expands || Selective && tier < PerkTier.Epic) return 0;
        if (!interest.TryGetValue(serial, out double roll))
            interest[serial] = roll = random.NextDouble();
        bool lastSlot = freeSlots == 1 && !expands && tier < PerkTier.Epic;
        double chance = .31 + .15 * (int)tier + .18 * curiosity +
            (useful ? .12 + .25 * intelligence : 0) - (lastSlot ? .27 : 0);
        if (roll >= Math.Min(.98, chance)) return 0;
        float room = expands && freeSlots <= 1 ? 10f + 5f * curiosity : 0;
        return 9f + 3f * (int)tier + (useful ? 3f + 6f * intelligence : 0) + room - (float)roll * 2f;
    }
}

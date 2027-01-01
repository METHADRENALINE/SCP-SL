using System;

namespace Methadrenaline.Npcs;

internal static class FieldTactics
{
    internal static bool MoveWhileHealing(bool moving, bool threat, float caution, float boldness, double roll) =>
        (moving || threat) && roll < Math.Min(.96f, .28f + (moving ? .27f : 0f) + .21f * boldness +
            (threat ? .36f : -.16f) * caution);

    internal static bool NearMarker(float squaredDistance, float height) =>
        squaredDistance is >= 9f and <= 289f && Math.Abs(height) < 4f;

    internal static bool MarkerTracking(double networkTime) => networkTime % 3d < 1.1d;

    internal static bool ShouldReload(int rounds, int capacity, float caution, bool safeAdvance, float intelligence) =>
        capacity > 0 && (rounds < capacity * (.3f + .45f * caution) || safeAdvance &&
            capacity - rounds >= 5 && rounds < capacity * (.62f + .22f * intelligence));

    internal static float ChargeChance(float chance, bool cry, float sinceSight, float sinceCry) =>
        chance * (cry ? 1f : sinceSight < 5f || sinceCry < 7f ? .8f : .32f);

    internal static float PizzaRoom(float current, float maximum) =>
        current >= maximum * .8f ? 0f : Math.Max(0f, maximum - current);

    internal static float PizzaChance(float room, float caution, float intelligence, bool lowStamina) =>
        room < 5f ? 0f : Math.Min(1f, room / 15f) *
            Math.Min(.99f, .22f + .25f * caution + .49f * intelligence + (lowStamina ? .18f : 0f));
}

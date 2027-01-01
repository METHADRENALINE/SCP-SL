namespace Methadrenaline.Npcs;

internal static class FriendshipPolicy
{
    internal static float Openness(float curiosity, float caution, bool hostile) =>
        (.006f + .018f * curiosity + .01f * caution) * (hostile ? .35f : 1f);

    internal static float RescueChance(float boldness, float intelligence, float health) =>
        .56f + .21f * boldness + .17f * intelligence - (health < .3f ? .24f : 0f);

    internal static bool CatchUp(float distance, float unseenFor, float intelligence, float caution) =>
        unseenFor < 1.5f + 2.5f * intelligence &&
        distance > (unseenFor > 0f ? 1.5f : 2.8f + 1.2f * caution);
}

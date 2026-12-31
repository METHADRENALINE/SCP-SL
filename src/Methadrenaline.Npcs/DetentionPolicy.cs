namespace Methadrenaline.Npcs;

internal static class DetentionPolicy
{
    internal const float CuffInterval = .85f;

    internal static float FollowGap(float caution, float boldness, bool danger) =>
        3.2f + 1.8f * caution - .6f * boldness + (danger ? 1.5f : 0f);

    internal static bool CanAdd(int count, float distance, float health, bool underFire, float boldness, float caution)
    {
        if (count == 0) return true;
        if (underFire || health < .3f + .3f * caution) return false;
        float reach = System.Math.Max(3f, 9f + 3f * boldness - count * (.8f + caution));
        return distance <= reach;
    }

    internal static float BoardingTime(float patience, float caution, bool evacuating) =>
        evacuating ? 1.35f : 1.8f + 1.65f * patience + .8f * caution;

    internal static bool Regroup(float distance, bool checkpoint, bool waiting, float urgency) =>
        distance > (waiting ? 5.5f : checkpoint ? 6.8f : 9f) + urgency;
}

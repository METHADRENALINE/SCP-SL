using System;

namespace Methadrenaline.Server.Core;

internal static class FortuneCoinPolicy
{
    internal const float FullVolumeRange = 7f;
    internal const float VoiceRange = 22f;
    internal static bool InEarshot(float distanceSquared) => distanceSquared <= VoiceRange * VoiceRange;

    internal static T? ChooseRecommendation<T>(T? current, Func<T?> findAlternative, Func<T, bool> isThreatened)
        where T : class
    {
        if (current == null) return findAlternative();
        if (!isThreatened(current)) return current;

        var alternative = findAlternative();
        return alternative != null && !isThreatened(alternative) ? alternative : current;
    }
}

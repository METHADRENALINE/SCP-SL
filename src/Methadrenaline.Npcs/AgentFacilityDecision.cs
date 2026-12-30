namespace Methadrenaline.Npcs;

internal static class AgentFacilityDecision
{
    internal static byte GeneratorControl(bool open, bool defend) =>
        !open ? (byte)0 : defend ? (byte)2 : (byte)1;

    internal static float WatchPartnerChance(float curiosity, float caution, bool partner, bool working) =>
        .08f + .2f * curiosity + .12f * caution + (partner ? .34f : 0f) + (working ? .2f : 0f);

    internal static float PocketWeight(float forward, float preferredSide, float curiosity, bool revisiting) =>
        (1f + .5f * forward * (1f - curiosity) + .25f * preferredSide) * (revisiting ? 1.3f : 1f);

    internal static bool WitnessedTheft(int witnesses, int slot, bool remembersCard, bool seesPlayer, bool seesPickupSpot) =>
        (witnesses & 1 << slot) != 0 && remembersCard && seesPlayer && seesPickupSpot;

    internal static bool MayRefine(bool reusable, bool hasGateAccess, bool hasCheckpointAccess, bool preserveAccess) =>
        reusable && (!preserveAccess || !hasGateAccess && !hasCheckpointAccess);

    internal static float ExperimentChance(bool solo, bool hasBackup, float curiosity, float caution) =>
        solo && hasBackup ? .38f * curiosity * (1f - .85f * caution) : 0f;

    internal struct Attempts
    {
        private object? last;
        private int state;
        private int failures;
        private float retryAt;

        internal bool CanTry(object target, int observedState, float now) =>
            !ReferenceEquals(target, last) || observedState != state || now >= retryAt;

        internal void Failed(object target, int observedState, float now)
        {
            if (!ReferenceEquals(target, last) || observedState != state || now > retryAt + 5f) failures = 0;
            last = target;
            state = observedState;
            if (++failures < 3) { retryAt = now; return; }
            failures = 0;
            retryAt = now + 18f;
        }
    }
}

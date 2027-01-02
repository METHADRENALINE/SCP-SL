namespace Methadrenaline.Npcs;

internal static class AgentFacilityDecision
{
    internal static byte GeneratorControl(bool open, bool defend) =>
        !open ? (byte)0 : defend ? (byte)2 : (byte)1;

    internal static float CheckpointInterest(bool guard, bool needsGun, bool full, float curiosity) =>
        System.Math.Min(.89f, (guard ? .45f : .11f) + .29f * curiosity + (needsGun ? .19f : 0f)) *
            (full ? .64f : 1f);

    internal static bool AcrossArmory(float depth, float targetDepth, float lateral, bool crossing) =>
        System.Math.Abs(targetDepth) > .12f &&
        depth * System.Math.Sign(targetDepth) < (crossing && System.Math.Abs(lateral) < .85f ? .8f : 0f);

    internal static float ShelterChance(float caution, float courage, bool armed, bool canPhase) =>
        canPhase ? 0f : (.17f + .38f * caution + .18f * (1f - courage)) * (armed ? .65f : 1f);

    internal static bool TimeToEnter(float distance, float closingIn, float processingIn, float reaction) =>
        closingIn > distance / 3.5f + reaction + .7f && processingIn > closingIn + .5f;

    internal static float WatchPartnerChance(float curiosity, float caution, bool partner, bool working) =>
        .08f + .2f * curiosity + .12f * caution + (partner ? .34f : 0f) + (working ? .2f : 0f);

    internal static float PocketWeight(float forward, float preferredSide, float curiosity, bool revisiting) =>
        (1f + .5f * forward * (1f - curiosity) + .25f * preferredSide) * (revisiting ? 1.3f : 1f);

    internal static bool WitnessedTheft(int witnesses, int slot, bool remembersCard, bool seesPlayer, bool seesPickupSpot) =>
        (witnesses & 1 << slot) != 0 && remembersCard && seesPlayer && seesPickupSpot;

    internal static bool MayRefine(bool reusable, bool hasGateAccess, bool hasCheckpointAccess, bool preserveAccess) =>
        reusable && (!preserveAccess || !hasGateAccess && !hasCheckpointAccess);

    internal static int RefinementPriority(int cyclesToO5, bool wantsO5, bool expendable, bool likesRefining)
    {
        if (wantsO5 && cyclesToO5 > 0) return 7 - cyclesToO5;
        if (expendable) return 2;
        return likesRefining || wantsO5 ? 1 : 0;
    }

    internal static float ContinueRefiningChance(float curiosity, bool likesRefining, bool lastStep) =>
        System.Math.Min(.98f, .38f + .44f * curiosity + (likesRefining ? .16f : 0f) + (lastStep ? .22f : 0f));

    internal static float ExperimentChance(bool solo, bool hasBackup, float curiosity, float caution) =>
        solo && hasBackup ? .38f * curiosity * (1f - .85f * caution) : 0f;

    internal static float MedicineChance(bool safe, bool hasMedkit, bool canCollect, float curiosity,
        float intelligence, float caution) =>
        !safe || !hasMedkit || !canCollect ? 0f : .23f + .2f * curiosity + .32f * intelligence + .16f * caution;

    internal static float SpareCardChance(bool solo, bool safe, bool protectsAccess, bool ambitious,
        float curiosity, float caution) =>
        !solo || !safe || !protectsAccess ? 0f :
            (.18f + .33f * curiosity + (ambitious ? .28f : 0f)) * (1f - .65f * caution);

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

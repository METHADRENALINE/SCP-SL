namespace Methadrenaline.Npcs;

internal struct BeamResponse
{
    private float lastCue;
    private float reactAt;
    private bool evades, evadesBeforeRage, committed;
    internal bool Active { get; private set; }
    internal bool Withdrawing { get; private set; }
    internal bool AvoidingCharge => Active && evades && !committed;

    internal void Notice(float now, float reaction, float roll, float intelligence, float preservation, float boldness)
    {
        Active = true;
        lastCue = now;
        reactAt = now + reaction;
        float chance = .32f + .38f * intelligence + .35f * preservation - .11f * boldness;
        evades = roll < chance;
        evadesBeforeRage = roll < chance + .62f * (1f - chance);
        committed = false;
    }

    internal bool Update(float now, bool dangerous, bool perceived, float distance, float? rageLeft)
    {
        if (!Active) return false;
        if (perceived && dangerous) lastCue = now;
        if (perceived && !dangerous || now - lastCue > .65f)
        {
            this = default;
            return false;
        }
        committed = rageLeft.HasValue && (committed || rageLeft.Value <= .65f + distance / 8f);
        Withdrawing = now >= reactAt && (rageLeft.HasValue ? AvoidingCharge : evadesBeforeRage);
        return Withdrawing;
    }

    internal static float PrepareChance(float intelligence, float boldness, float caution, float health, bool recentSight) =>
        .08f + .35f * intelligence + .37f * boldness - .14f * caution + .12f * health + (recentSight ? .12f : 0f);

    internal static bool KeepCharge(bool secondary, bool firing, bool careful, float until, float now, bool loaded) =>
        secondary && !firing && !careful && now < until && loaded;
}

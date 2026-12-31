namespace Methadrenaline.Npcs;

internal struct BeamResponse
{
    private float lastCue;
    private float reactAt;
    private bool evades;
    internal bool Active { get; private set; }
    internal bool Withdrawing { get; private set; }
    internal bool AvoidingCharge => Active && evades;

    internal void Notice(float now, float reaction, float roll, float intelligence, float preservation, float boldness)
    {
        Active = true;
        lastCue = now;
        reactAt = now + reaction;
        evades = roll < .32f + .38f * intelligence + .35f * preservation - .11f * boldness;
    }

    internal bool Update(float now, bool dangerous, bool perceived, float distance, float rageLeft)
    {
        if (!Active) return false;
        if (perceived && dangerous) lastCue = now;
        if (perceived && !dangerous || now - lastCue > .65f)
        {
            this = default;
            return false;
        }
        if (rageLeft <= .65f + distance / 8f) evades = false;
        Withdrawing = evades && now >= reactAt;
        return Withdrawing;
    }

    internal static float PrepareChance(float intelligence, float boldness, float caution, float health, bool recentSight) =>
        .08f + .35f * intelligence + .37f * boldness - .14f * caution + .12f * health + (recentSight ? .12f : 0f);

    internal static bool KeepCharge(bool secondary, bool firing, bool careful, float until, float now, bool loaded) =>
        secondary && !firing && !careful && now < until && loaded;
}

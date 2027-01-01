using System;

namespace Methadrenaline.Npcs;

internal struct HitReaction
{
    internal float ReactAt { get; private set; }
    internal float Until { get; private set; }
    internal bool Retreat { get; private set; }
    internal bool Active(float now) => now >= ReactAt && now < Until;

    internal static float Bearing(float yaw, float intelligence, float error) =>
        (float)Math.Round(yaw / 45f) * 45f + error * (14f - 8f * intelligence);

    internal static float TurnSpeed(float reaction) => 500f - 410f * reaction;

    internal bool Start(float now, float reaction, bool human, bool armed, float health,
        float caution, float boldness, float roll)
    {
        if (now < Until) return false;
        ReactAt = now + reaction * .45f;
        Until = ReactAt + 1.05f;
        float risk = .12f + .26f * caution + .5f * (1f - health) - .2f * boldness;
        Retreat = human && (!armed || roll < Math.Max(.04f, risk));
        return true;
    }
}

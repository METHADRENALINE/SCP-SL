using System;

namespace Methadrenaline.Npcs;

internal struct WarheadDecision
{
    private int considered;
    private float closest, deadline;

    internal bool CheckPanel(bool hasCard, bool knownLocked, bool knownOpen, float distance,
        float curiosity, float boldness, float health, Random random)
    {
        if (!knownOpen && !hasCard && (knownLocked || distance > 36f)) return false;
        int opportunity = knownOpen ? 3 : hasCard ? 2 : 1;
        if (opportunity <= considered) return false;
        considered = opportunity;
        float chance = knownOpen ? .92f : hasCard ? .45f + .27f * boldness + .19f * curiosity :
            .08f + .28f * curiosity;
        return random.NextDouble() < chance * (.5f + .5f * Math.Min(1f, health));
    }

    internal bool MakingProgress(float distance, float now)
    {
        if (deadline == 0 || distance < closest - .75f)
        {
            closest = distance;
            deadline = now + (distance < 3f ? 5f : 9f);
        }
        return now < deadline;
    }

    internal void ResetProgress() => deadline = 0;
}

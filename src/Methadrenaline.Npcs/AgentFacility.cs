using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private Vector3? lastPocketExit;

    private void ResetFacilityMemory()
    {
        lastPocketExit = null;
        generatorAttempts = panelAttempts = default;
        lastLeverArmed = false;
        surfaceSearchUntil = shutdownUntil = 0;
        sawPanelUnlocked = false;
        lastCaptor = lastPrisoner = null;
        lastWeaponCarrier = null;
        forgetWeaponAt = lookBackAt = lookBackUntil = 0;
        risksRelease = random.NextDouble() < .04f + .16f * profile.Boldness * (1f - profile.Intelligence);
        refiningAlly = null;
        triedExtraItem = false;
        waitForAllyUntil = checkAllyAt = 0;
    }

    private void ChoosePocketExit(float now)
    {
        var exits = area!.PocketExits;
        if (Intent == Intent.Escape && Goal is { } selected && exits.Contains(selected) && !RecentlyFailed(selected, now))
            return;

        var eye = Player.Camera;
        Vector3 forward = Flat(eye.forward).normalized;
        Vector3 right = Vector3.Cross(Vector3.up, forward) * profile.Bias;
        Vector3? best = null;
        float weight = 0;
        foreach (var exit in exits)
        {
            if (RecentlyFailed(exit, now)) continue;
            Vector3 delta = Flat(exit - eye.position);
            Vector3 entrance = eye.position + Vector3.ClampMagnitude(delta, 5f);
            if (!CanInspect(entrance, 6f)) continue;
            Vector3 direction = delta.normalized;
            float value = AgentFacilityDecision.PocketWeight(Vector3.Dot(forward, direction),
                Vector3.Dot(right, direction), profile.Curiosity, lastPocketExit == exit);
            weight += value;
            if (random.NextDouble() * weight < value) best = exit;
        }
        if (best.HasValue)
        {
            lastPocketExit = best;
            Set(Intent.Escape, best, true);
            return;
        }
        LookAround(now);
    }
}

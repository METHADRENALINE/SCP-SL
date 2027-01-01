using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private Player? coverTarget;
    private int coverLife;
    private float attackUntil, decideCoverAt, blendUntil;

    private void ResetCover()
    {
        coverTarget = null;
        coverLife = 0;
        attackUntil = decideCoverAt = blendUntil = 0;
    }

    private void BreakCover(Player shooter, float now)
    {
        if (companion?.Player == shooter) LeavePair();
        coverTarget = shooter;
        coverLife = shooter.LifeId;
        attackUntil = now + 8f;
        blendUntil = 0;
        partner = null;
    }

    private bool CoverAllowsAttack(Player target) =>
        !KnowsAlly(target) ||
        target == coverTarget && target.LifeId == coverLife && Time.realtimeSinceStartup < attackUntil ||
        RoundParticipants.CouncilTimeLeft(Player) is <= 20;

    private void ObserveCover(float now)
    {
        int remaining = RoundParticipants.CouncilTimeLeft(Player) ?? 360;
        if (remaining <= 20 && companion != null) LeavePair();
        if (remaining <= 20 || visibleEnemy != null)
        {
            blendUntil = 0;
            if (visibleEnemy != null && visibleEnemy == coverTarget && visibleEnemy.LifeId == coverLife)
                attackUntil = now + 8f;
            return;
        }
        if (now < decideCoverAt || now < attackUntil) return;

        Player? candidate = null;
        float best = float.MaxValue;
        bool exposed = false;
        int witnesses = 0;
        foreach (var other in Service.Scene)
        {
            if (other.IsDestroyed || !CanSeeTarget(other) || other.IsHost || other.IsTutorial) continue;
            if (!KnowsAlly(other)) return;
            witnesses++;
            var offset = Player.Position - other.Position;
            if (offset.sqrMagnitude > 400f) continue;
            bool turnedAway = Vector3.Dot(other.Camera.forward, offset.normalized) < .1f;
            float score = offset.magnitude + (WeaponDrawn(other) ? 2f : 0f) -
                (turnedAway ? 3f : 0f) + profile.Range(-1f, 1f);
            if (score >= best) continue;
            best = score;
            candidate = other;
            exposed = turnedAway;
        }
        if (candidate == null) return;
        float urgency = Mathf.InverseLerp(130f, 20f, remaining);
        decideCoverAt = now + profile.Range(2f, 5f) * (1f - .7f * urgency);
        float risk = (witnesses - 1) * (.8f + profile.SelfPreservation + profile.Intelligence) * (1f - .9f * urgency);
        float chance = (.05f + .2f * profile.Boldness + (exposed ? .18f : 0f) + .75f * urgency) / (1f + risk);
        if ((FindGun() != null || HasSpecialWeapon()) && random.NextDouble() < chance)
        {
            BreakCover(candidate, now);
            return;
        }
        if (now >= blendUntil && remaining > 35 && random.NextDouble() < .35f + .45f * profile.Intelligence)
            blendUntil = now + profile.Range(4f, 10f);
    }
}

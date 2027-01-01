using System.Collections.Generic;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using PlayerRoles;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly Dictionary<Player, (int Count, float Expires, float ReactAt)> replies = new();
    private Player? replyTarget, hitAlly, witnessedAttacker;
    private float hitAllyUntil, witnessedUntil;
    private bool learnedReprisals;
    internal bool ReturningFire { get; private set; }

    private bool MayAttack(Player other)
    {
        if (companion?.Player == other && !JudgedHostile(other)) return false;
        if (WantsCardRevenge(other)) return true;
        if (Avoids096(other) || !Enemies(Player, other)) return false;
        if (RoundParticipants.IsCouncilAgent(Player) || JudgedHostile(other)) return true;
        if (RoundParticipants.Mode is "plain" or "blackout" && Player.Role is RoleTypeId.ClassD or RoleTypeId.Scientist &&
            other.Role is RoleTypeId.ClassD or RoleTypeId.Scientist)
            return witnessedAttacker == other && Time.realtimeSinceStartup < witnessedUntil ||
                fightsRivalCivilians && (FindGun() != null || HasSpecialWeapon()) ||
                other.CurrentItem is { } held && UsefulLoot.Category(held.Type) is ItemCategory.Firearm or ItemCategory.SpecialWeapon &&
                CanSeeTarget(other);
        return true;
    }

    private void ResetReprisals()
    {
        ResetFriendship();
        replies.Clear();
        replyTarget = hitAlly = witnessedAttacker = null;
        hitAllyUntil = witnessedUntil = 0;
        ReturningFire = false;
    }

    internal void ForgetAttacker(Player player)
    {
        replies.Remove(player);
        if (replyTarget == player) replyTarget = null;
        if (hitAlly == player) hitAlly = null;
        if (witnessedAttacker == player) witnessedAttacker = null;
    }

    internal void HitFriendly(Player ally)
    {
        if (!Player.IsHuman || ally == Player || companion?.Player == ally || !ally.IsAlive || Enemies(Player, ally) ||
            !CanSeeTarget(ally) || CanHealByShot(Player, ally)) return;
        float now = Time.realtimeSinceStartup;
        if (hitAlly == ally && now < hitAllyUntil) return;
        hitAlly = ally;
        hitAllyUntil = now + 5f;
        bool armed = ally.CurrentItem is FirearmItem;
        bool facing = Vector3.Dot(ally.Camera.forward, (Player.Position - ally.Position).normalized) > .72f;
        if (visibleEnemy != null || random.NextDouble() >= PerceptionRules.ReprisalRisk(armed, facing,
            profile.SelfPreservation, profile.Intelligence, learnedReprisals)) return;
        friendlyShot = ally.Position;
        dodgeUntil = now + profile.Range(.8f, 1.9f);
        partner = null;
        NextDecision = Mathf.Min(NextDecision, now + profile.Reaction);
    }

    internal void ShotByAlly(Player attacker)
    {
        if (!Player.IsHuman || !Player.IsAlive || !attacker.IsHuman || companion?.Player == attacker ||
            Enemies(Player, attacker) || attacker == Player) return;
        if (!CanSeeTarget(attacker) || CanHealByShot(attacker, Player)) return;
        if (Recall(attacker)?.Stray == true && random.NextDouble() < .36f + .38f * profile.Intelligence + .22f * profile.Trust) return;
        float now = Time.realtimeSinceStartup;
        if (!replies.TryGetValue(attacker, out var debt) || now >= debt.Expires)
            debt = (0, 0, now + profile.Reaction * profile.Range(.55f, 1.4f));
        replies[attacker] = (debt.Count + 1, now + 4f + 6f * profile.Boldness, debt.ReactAt);
        Journal?.Emit("npc.reprisal", new { shots = debt.Count + 1, reactIn = Mathf.Max(0, debt.ReactAt - now) }, target: attacker);
        NextDecision = Mathf.Min(NextDecision, debt.ReactAt);
    }

    private bool OwesReply(Player target) => replyTarget == target && !target.IsDisarmed && replies.TryGetValue(target, out var debt) && Time.realtimeSinceStartup < debt.Expires;

    private void SpendReply(Player target)
    {
        if (!replies.TryGetValue(target, out var debt)) return;
        if (debt.Count == 1) ForgetAttacker(target);
        else replies[target] = (debt.Count - 1, debt.Expires, debt.ReactAt);
    }

    private bool TryReprisal(float now, bool keepRoute = false)
    {
        if (replies.Count == 0 || Player.IsDisarmed || FindGun() == null) return false;
        Player? expired = null;
        bool urgent = visibleEnemy is { } threat && Enemies(Player, threat) &&
            (Player.Position - threat.Position).sqrMagnitude < (LooksLikeScp(threat) ? 225f : 20.25f);
        foreach (var pair in replies)
        {
            var attacker = pair.Key;
            var debt = pair.Value;
            if (now >= debt.Expires || attacker.IsDestroyed || !attacker.IsAlive || attacker.IsDisarmed || Enemies(Player, attacker))
            { expired = attacker; continue; }
            if (!PerceptionRules.AnswerHit(debt.Count, urgent, profile.Boldness, now - debt.ReactAt) ||
                !CanSeeTarget(attacker)) continue;
            Vector3 point = AimPoint(attacker);
            replyTarget = visibleEnemy = attacker;
            observationStart = now;
            Journal?.Contact(attacker, point, now, "reprisal");
            if (!keepRoute) Set(Intent.Fight, null, aim: point);
            return true;
        }
        if (expired != null) ForgetAttacker(expired);
        replyTarget = null;
        return false;
    }
}

using System.Collections.Generic;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using PlayerRoles;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly Dictionary<Player, int> replies = new();
    private Player? replyTarget;
    internal bool ReturningFire { get; private set; }

    private bool MayAttack(Player other)
    {
        if (WantsCardRevenge(other)) return true;
        if (Avoids096(other) || !Enemies(Player, other)) return false;
        if (RoundParticipants.IsCouncilAgent(Player) || RoundParticipants.IsCouncilAgent(other)) return true;
        if (RoundParticipants.Mode is "plain" or "blackout" && Player.Role is RoleTypeId.ClassD or RoleTypeId.Scientist &&
            other.Role is RoleTypeId.ClassD or RoleTypeId.Scientist)
            return fightsRivalCivilians || threatenUntil > Time.realtimeSinceStartup;
        return true;
    }

    private void ResetReprisals()
    {
        replies.Clear();
        replyTarget = null;
        ReturningFire = false;
    }

    internal void ForgetAttacker(Player player)
    {
        replies.Remove(player);
        if (replyTarget == player) replyTarget = null;
    }

    internal void ShotByAlly(Player attacker)
    {
        if (!Player.IsHuman || !Player.IsAlive || !attacker.IsHuman || Enemies(Player, attacker) || attacker == Player) return;
        if (CanHealByShot(attacker, Player)) return;
        replies.TryGetValue(attacker, out int shots);
        replies[attacker] = shots + 1;
    }

    private bool OwesReply(Player target) => replyTarget == target && replies.ContainsKey(target);

    private void SpendReply(Player target)
    {
        if (!replies.TryGetValue(target, out int remaining)) return;
        if (remaining == 1) ForgetAttacker(target);
        else replies[target] = remaining - 1;
    }

    private bool TryReprisal(float now, bool keepRoute = false)
    {
        if (replies.Count == 0 || Player.IsDisarmed || FindGun() == null) return false;
        foreach (var attacker in replies.Keys)
        {
            if (attacker.IsDestroyed || !attacker.IsAlive || Enemies(Player, attacker)) continue;
            Vector3 point = AimPoint(attacker);
            if ((point - Player.Camera.position).sqrMagnitude > 45 * 45 || !ClearLine(Player.Camera.position, point)) continue;
            replyTarget = visibleEnemy = attacker;
            observationStart = now;
            if (!keepRoute) Set(Intent.Fight, null, aim: point);
            return true;
        }
        replyTarget = null;
        return false;
    }
}

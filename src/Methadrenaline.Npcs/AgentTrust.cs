using System.Collections.Generic;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using PlayerRoles;
using UnityEngine;
using Response = Methadrenaline.Npcs.Suspicion.Response;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly Dictionary<Player, Suspicion> suspicions = new();
    private readonly List<Player> nearbyAllies = new();
    private float trustCheck, cautionAfter;
    private Player? waryOf;
    private int betrayals;

    private void ResetTrust()
    {
        suspicions.Clear();
        nearbyAllies.Clear();
        trustCheck = cautionAfter = 0;
        betrayals = 0;
        waryOf = null;
        ResetCover();
        ForgetArrest();
        ClearDepartures();
    }

    internal void ForgetSubject(Player subject)
    {
        if (waryOf == subject) waryOf = null;
        suspicions.Remove(subject);
        ForgetArrest(subject);
        ForgetDeparture(subject);
    }

    private bool KnowsAlly(Player subject)
    {
        if (subject == Player || subject == companion?.Player) return true;
        var role = ApparentRole(Player, subject);
        return role.IsHuman() && !HitboxIdentity.IsEnemy(Player.Role, role);
    }

    private Suspicion? Recall(Player subject) =>
        suspicions.TryGetValue(subject, out var record) && record.Life == subject.LifeId ? record : null;

    private Suspicion Evidence(Player subject) =>
        Recall(subject) ?? (suspicions[subject] = new Suspicion(subject.LifeId));

    private bool Distrust(Player subject) => Recall(subject) is { Reaction: >= Response.Withdraw };

    private bool JudgedHostile(Player subject) => Recall(subject) is { Reaction: Response.Engage } &&
        subject.IsAlive && !subject.IsDisarmed;

    private static bool WeaponDrawn(Player person) => person.CurrentItem is { } item &&
        (item.Type is ItemType.Jailbird or ItemType.SCP1509 ||
            UsefulLoot.Category(item.Type) is ItemCategory.Firearm or ItemCategory.SpecialWeapon);

    private void Reconsider(Player subject, Suspicion record, float now, string? reason = null)
    {
        var before = record.Reaction;
        record.Reaction = record.Decide(now, profile.Boldness, profile.SelfPreservation,
            Mathf.Max(0, profile.Trust - .12f * betrayals), record.Armed, prefersDetention);
        if (before == record.Reaction && reason == null) return;
        if (record.Reaction >= Response.Withdraw)
        {
            if (partner == subject) partner = null;
            if (patient == subject) patient = null;
            if (refiningAlly == subject) refiningAlly = null;
            if (companion?.Player == subject && record.CanAccuse(now)) LeavePair();
        }
        if (record.Reaction == Response.Engage) ForgetAttacker(subject);
        if (record.Reaction != Response.None)
            NextDecision = Mathf.Min(NextDecision, now + profile.Reaction);
        Journal?.Emit("npc.suspicion", new
        {
            reason = reason ?? "review", score = record.Score(now), record.Confirmed, action = record.Reaction.ToString()
        }, target: subject);
    }

    private void SuspectReturn(Player subject, float now)
    {
        var record = Evidence(subject);
        record.Hint(now, .15f + .18f * profile.Intelligence);
        Reconsider(subject, record, now, "missing_companions");
    }

    private void ObserveTrust(float now)
    {
        if (now < trustCheck || !Player.IsHuman || RoundParticipants.Mode is not ("plain" or "blackout")) return;
        trustCheck = now + profile.Range(.48f, .73f);
        if (RoundParticipants.IsCouncilAgent(Player))
        {
            ObserveCover(now);
            return;
        }
        nearbyAllies.Clear();
        if (visibleEnemy == null && !evacuating)
        {
            var eye = Player.Camera;
            float range = Mathf.Min(SightRange(), 17f);
            foreach (var other in Service.Scene)
            {
                if (other == Player || other.IsDestroyed || !other.IsAlive || other.IsDisarmed ||
                    !InView(other.Position - eye.position, eye.forward, range) || !KnowsAlly(other) || !CanSeeTarget(other)) continue;
                nearbyAllies.Add(other);
                if (nearbyAllies.Count >= 12) break;
            }
            ObserveDepartures(now);
            foreach (var armed in nearbyAllies)
            {
                if (armed.CurrentItem is not FirearmItem || !AimingAtAlly(armed)) continue;
                var record = Evidence(armed);
                if (!record.Confirmed && record.Aimed(now)) Reconsider(armed, record, now, "aim");
            }
        }
        waryOf = null;
        float concern = 0;
        foreach (var pair in suspicions)
        {
            var other = pair.Key;
            var record = pair.Value;
            if (other.IsDestroyed || !other.IsAlive || record.Life != other.LifeId) continue;
            bool seen = CanSeeTarget(other);
            if (seen) record.Armed = WeaponDrawn(other);
            Reconsider(other, record, now);
            if (!seen || other.IsDisarmed || record.Reaction is Response.None or Response.Engage) continue;
            float score = record.Score(now);
            if (score <= concern) continue;
            concern = score;
            waryOf = other;
        }
    }

    private bool AimingAtAlly(Player shooter)
    {
        var eye = shooter.Camera;
        bool PointsAt(Player ally)
        {
            var line = AimPoint(ally) - eye.position;
            return line.sqrMagnitude > 2.25f && Vector3.Dot(line.normalized, eye.forward) > .996f &&
                ClearLine(eye.position, eye.position + line);
        }
        if (PointsAt(Player)) return true;
        foreach (var ally in nearbyAllies)
            if (ally != shooter && !JudgedHostile(ally) && PointsAt(ally)) return true;
        return false;
    }

    private bool InCrossfire(Player attacker, Player victim)
    {
        var origin = attacker.Camera.position;
        var shot = (AimPoint(victim) - origin).normalized;
        foreach (var other in Service.Scene)
        {
            if (other == Player || other == victim || other == attacker || other.IsDestroyed ||
                !other.IsAlive || other.Role == RoleTypeId.Scp079 || KnowsAlly(other)) continue;
            var direction = AimPoint(other) - origin;
            float along = Vector3.Dot(direction, shot);
            if (along > 0 && direction.sqrMagnitude - along * along < 2.25f &&
                CanSeeTarget(other) && ClearLine(origin, origin + direction)) return true;
        }
        return false;
    }

    internal void WitnessAssault(Player attacker, Player victim, float now, bool killed, bool ranged, bool singleReply)
    {
        if (Player == attacker || Player.IsDestroyed || !Player.IsHuman || !Player.IsAlive || Player.Health <= 0 ||
            (Player.Position - attacker.Position).sqrMagnitude > 45f * 45f ||
            RoundParticipants.IsCouncilAgent(Player) || !KnowsAlly(attacker) || !KnowsAlly(victim) ||
            !CanSeeTarget(attacker) || victim != Player && !CanSeeTarget(victim)) return;
        if (victim == Player && hitAlly == attacker && now < hitAllyUntil ||
            victim != Player && Recall(victim)?.Provoked(attacker.LifeId, now) == true) return;
        bool stray = ranged && InCrossfire(attacker, victim);
        var record = Evidence(attacker);
        bool known = record.Confirmed;
        if (!record.Assault(victim.LifeId, now, Time.frameCount, victim == Player, stray, killed, WeaponDrawn(victim), singleReply)) return;
        if (!known && record.Confirmed) betrayals++;
        record.Armed = WeaponDrawn(attacker);
        Reconsider(attacker, record, now, stray ? "crossfire" : killed ? "kill" : victim == Player ? "hit" : "assault");
        if (stray || (!killed && now < record.WarnAfter) || !record.CanAccuse(now)) return;
        record.WarnAfter = now + 12f;
        if (random.NextDouble() > .36f + .32f * profile.Intelligence + .23f * profile.Boldness) return;
        foreach (var listener in Service.Actors)
            if (listener != this && listener.Player != attacker) listener.HearWarning(Player, attacker, now);
    }

    private void HearWarning(Player witness, Player subject, float now)
    {
        if (Player.IsDestroyed || !Player.IsAlive || !Player.IsHuman || RoundParticipants.IsCouncilAgent(Player) ||
            !KnowsAlly(witness) || !KnowsAlly(subject) || Distrust(witness) || Recall(subject)?.Confirmed == true) return;
        float range = AudibleRange(10f);
        bool local = (Player.Position - witness.Position).sqrMagnitude <= range * range &&
            ClearLine(Player.Camera.position, witness.Camera.position);
        if (!local && (witness.IsDisarmed || !SharesRadio(witness, out _))) return;
        float confidence = .24f + .44f * profile.Trust + .13f * profile.Intelligence +
            (witness == partner || witness == companion?.Player ? .19f : 0f);
        if (random.NextDouble() >= confidence) return;
        var record = Evidence(subject);
        record.Hint(now, .19f + .24f * confidence);
        Reconsider(subject, record, now, local ? "warning" : "radio");
    }

    private bool TryCaution(float now)
    {
        if (waryOf is not { } subject || visibleEnemy != null || Player.IsDisarmed || ridingLift || crossing ||
            evacuating || approachLocked || grenadePrimed || subject.IsDestroyed || subject.IsDisarmed ||
            Recall(subject) is not { } record || !CanSeeTarget(subject)) return false;
        if (record.Reaction == Response.Detain && TryArrestSuspect(subject, now)) return true;
        if (now < cautionAfter || record.Reaction is Response.None or Response.Engage) return false;
        cautionAfter = now + profile.Range(3f, 6f);
        var point = AimPoint(subject);
        RememberShot(subject.Position, point);
        alertUntil = now + profile.Range(.6f, 1.4f);
        if (record.Reaction == Response.Withdraw)
        {
            Flee(subject.Position, now, point);
            return true;
        }
        if (record.Reaction == Response.Watch) return false;
        if (FindGun() is { } gun) Equip(gun, now);
        Set(Intent.Support, null, aim: point);
        return true;
    }
}

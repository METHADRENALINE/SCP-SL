using System.Collections.Generic;
using System.Linq;
using InventorySystem.Items;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using PlayerRoles;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly HashSet<Agent> introductions = new();
    private Agent? companion;
    private bool leadsPair;
    private float companionSeenAt, rescueUntil, nextRescue;

    private static bool ProtectedCivilian(Player self, Player other)
    {
        if (other.Role is not (RoleTypeId.ClassD or RoleTypeId.Scientist)) return false;
        if (self.Role is RoleTypeId.ClassD or RoleTypeId.Scientist)
            return NpcPlugin.Instance?.Service.Find(self.ReferenceHub)?.companion?.Player == other;
        if (!other.IsDisarmed || RoundParticipants.Mode is not ("plain" or "blackout")) return false;
        return self.Team == Team.FoundationForces && other.Role == RoleTypeId.ClassD ||
            self.Team == Team.ChaosInsurgency && other.Role == RoleTypeId.Scientist;
    }

    private void ResetFriendship()
    {
        foreach (var other in introductions) other.introductions.Remove(this);
        introductions.Clear();
        LeavePair();
    }

    private void LeavePair()
    {
        var other = companion;
        if (partner == other?.Player) partner = null;
        companion = null;
        companionSeenAt = rescueUntil = nextRescue = 0;
        if (other?.companion == this) other.LeavePair();
    }

    private void ConsiderFriend(Player other, float now)
    {
        if (companion != null || Player.Role is not (RoleTypeId.ClassD or RoleTypeId.Scientist) ||
            other.Role != (Player.Role == RoleTypeId.ClassD ? RoleTypeId.Scientist : RoleTypeId.ClassD) ||
            Service.Find(other.ReferenceHub) is not { } peer || peer.companion != null || introductions.Contains(peer) ||
            RoundParticipants.Mode is not ("plain" or "blackout") || !OpenToFriend(peer, now) || !peer.OpenToFriend(this, now))
            return;
        introductions.Add(peer);
        peer.introductions.Add(this);
        float chance = Mathf.Sqrt(Openness() * peer.Openness());
        if (random.NextDouble() >= chance) return;
        bool lead = profile.Boldness + profile.Range(-.3f, .3f) > peer.profile.Boldness;
        JoinPair(peer, lead, now);
        peer.JoinPair(this, !lead, now);
    }

    private bool OpenToFriend(Agent peer, float now) =>
        !Player.IsDisarmed && !RoundParticipants.IsCouncilAgent(Player) && now >= threatenUntil &&
        visibleEnemy == null && !RemembersCardThief(peer) && !Distrust(peer.Player) && CanSeeTarget(peer.Player);

    private float Openness() =>
        FriendshipPolicy.Openness(profile.Curiosity, profile.SelfPreservation, fightsRivalCivilians);

    private void JoinPair(Agent peer, bool lead, float now)
    {
        companion = peer;
        leadsPair = lead;
        RememberCompanion(peer.Player, now);
        Journal?.Emit("npc.friend", new { lead }, target: peer.Player);
    }

    private void RememberCompanion(Player other, float now)
    {
        if (partner != other || (other.Position - partnerPosition).sqrMagnitude > .09f) lastPartnerMove = now;
        partner = other;
        partnerPosition = other.Position;
        companionSeenAt = now;
        partnerUntil = now + 1.5f + 2.5f * profile.Intelligence;
    }

    private bool TryStayWithFriend(float now)
    {
        if (companion == null || Distrust(companion.Player) || now < threatenUntil || visibleEnemy != null) return false;
        var other = companion.Player;
        if (other.IsDestroyed || !other.IsAlive) return false;
        if (other.DisarmedBy == Player) return EscortPrisoner(now);
        bool seen = CanSeeTarget(other);
        if (seen) RememberCompanion(other, now);
        if (leadsPair || partner != other || seen && other.IsDisarmed ||
            Service.Refinement.Find(this) is { Done: false }) return false;
        if (seen && FollowThroughLift(partnerPosition, other)) return true;
        float gap = Vector3.Distance(Player.Position, partnerPosition);
        if (!FriendshipPolicy.CatchUp(gap, now - companionSeenAt, profile.Intelligence, profile.SelfPreservation))
        {
            if (!seen || now - lastPartnerMove > 1f || Intent == Intent.Loot) return false;
            Set(Intent.Follow, null, aim: AimPoint(other));
            return true;
        }
        if (RecentlyFailed(partnerPosition, now) || RepeatingEntrance(now, partnerPosition - Player.Position)) return false;
        Set(Intent.Follow, partnerPosition, gap > 5f);
        return true;
    }

    private bool TryProtectFriend(float now)
    {
        if (companion is not { } peer || Distrust(peer.Player) || Player.IsDisarmed || now < cuffRefusedUntil || grenadePrimed ||
            LooksLikeScp(visibleEnemy) || !CanSeeTarget(peer.Player) || peer.Player.IsDisarmed) return false;
        var other = peer.Player;
        float distance = Vector3.Distance(Player.Position, other.Position);
        if (distance > 8f) return false;
        if (now < peer.rescueUntil)
        {
            if (other.CurrentItem?.Base is not IDisarmingItem { AllowDisarming: true }) return false;
            RememberCompanion(other, now);
            if (now >= equipUntil && Player.CurrentItem?.Base is { AllowHolster: true, TierFlags: not ItemTierFlags.Common })
                Player.CurrentItem = null;
            Set(Intent.Follow, distance > 2.2f ? other.Position : null, true, aim: AimPoint(other));
            return true;
        }
        if (now >= rescueUntil)
        {
            if (now < nextRescue || visibleEnemy != null) return false;
            nextRescue = now + .35f;
            if (!Player.Items.Any(item => item.Base is IDisarmingItem { AllowDisarming: true }) || !SeesReinforcements())
                return false;
            nextRescue = now + profile.Range(8f, 15f);
            if (random.NextDouble() >= FriendshipPolicy.RescueChance(profile.Boldness, profile.Intelligence,
                    Player.Health / Player.MaxHealth)) return false;
            rescueUntil = now + 3f;
        }
        return Cuff(other, distance, 0, now);
    }

    private bool SeesReinforcements()
    {
        Team allies = Player.Role == RoleTypeId.ClassD ? Team.ChaosInsurgency : Team.FoundationForces;
        foreach (var other in Service.Scene)
        {
            if (other == Player || other.IsDestroyed || !other.IsAlive || other.IsDisarmed ||
                ApparentRole(Player, other).GetTeam() != allies ||
                (other.Position - Player.Position).sqrMagnitude > 324f || !CanSeeTarget(other)) continue;
            return true;
        }
        return false;
    }
}

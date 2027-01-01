using System;
using System.Linq;
using HarmonyLib;
using Interactables;
using Interactables.Interobjects.DoorUtils;
using InventorySystem.Disarming;
using InventorySystem.Items;
using LabApi.Features.Wrappers;
using MapGeneration;
using Methadrenaline.Server;
using Mirror;
using PlayerRoles;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private static readonly Action<NetworkConnection, DisarmMessage> Disarm =
        AccessTools.MethodDelegate<Action<NetworkConnection, DisarmMessage>>(
            AccessTools.Method(typeof(DisarmingHandlers), "ServerProcessDisarmMessage"));

    private Player? lastWeaponCarrier;
    private int weaponCarrierLife;
    private float forgetWeaponAt;
    private bool risksRelease;

    private bool ArmedPrisoner(Player player)
    {
        float now = Time.realtimeSinceStartup;
        if (CanSeeTarget(player) && player.CurrentItem is { } held &&
            UsefulLoot.Category(held.Type) is ItemCategory.Firearm or ItemCategory.SpecialWeapon)
        {
            lastWeaponCarrier = player;
            weaponCarrierLife = player.LifeId;
            forgetWeaponAt = now + 5f + profile.Intelligence * 13f;
        }
        return lastWeaponCarrier == player && weaponCarrierLife == player.LifeId && now < forgetWeaponAt;
    }

    private bool CanLetGoOf(Item item)
    {
        if (item.Base is not IDisarmingItem { AllowDisarming: true } ||
            risksRelease && companion?.Player.DisarmedBy != Player) return true;
        if (!Service.Scene.Any(p => p.IsAlive && p.DisarmedBy == Player)) return true;
        return Player.Items.Any(other => other.Serial != item.Serial &&
            other.Base is IDisarmingItem { AllowDisarming: true });
    }

    private bool TryDetain(float now)
    {
        if (companion != null && TryProtectFriend(now)) return true;
        if (now < cuffRefusedUntil || Player.Team != Team.FoundationForces || !prefersDetention || Player.IsDisarmed ||
            RoundParticipants.Mode is "escort" or "hideandseek" or "paravoz" ||
            visibleEnemy is not { Role: RoleTypeId.ClassD, IsDisarmed: false } target ||
            observationStart > now || RoundParticipants.IsCouncilAgent(Player) ||
            !CanSeeTarget(target) || ArmedPrisoner(target) || WantsCardRevenge(target)) return false;
        int prisoners = 0;
        Player? threat = null;
        float nearest = Mathf.Min(18f, SightRange());
        foreach (var other in Service.Scene)
        {
            if (other == target || other == Player || !other.IsAlive) continue;
            if (other.DisarmedBy == Player)
            {
                if (RoundParticipants.BraceletSequenceStarted(other) && CanSeeTarget(other))
                    return EscortPrisoner(now);
                prisoners++;
                continue;
            }
            if (other.IsDisarmed || !MayAttack(other)) continue;
            var range = Vector3.Distance(Player.Position, other.Position);
            if (range > nearest || !CanSeeTarget(other) ||
                other.Role == RoleTypeId.ClassD && !ArmedPrisoner(other)) continue;
            threat = other;
            nearest = range;
        }
        if (threat != null)
        {
            visibleEnemy = focusedEnemy = threat;
            focusUntil = now + .75f;
            lastObservation = memory = threat.Position;
            return false;
        }
        float distance = Vector3.Distance(Player.Position, target.Position);
        if (!DetentionPolicy.CanAdd(prisoners, distance, Player.Health / Player.MaxHealth,
                now < threatenUntil || now < guardFlightUntil, profile.Boldness, profile.SelfPreservation))
            return EscortPrisoner(now);
        return Cuff(target, distance, prisoners, now);
    }

    private bool Cuff(Player target, float distance, int prisoners, float now)
    {
        var tool = Player.CurrentItem?.Base is IDisarmingItem { AllowDisarming: true }
            ? Player.CurrentItem : Player.Items.FirstOrDefault(item => item.Base is IDisarmingItem { AllowDisarming: true });
        if (tool == null) return false;
        if (!Equip(tool, now))
        {
            Set(Intent.Escort, distance > 2.6f ? target.Position : null, true, aim: AimPoint(target));
            return true;
        }
        if (!DisarmedPlayers.CanStartDisarming(Player.ReferenceHub, target.ReferenceHub)) return false;

        if (distance > 2.6f)
        {
            Set(Intent.Escort, target.Position, true, aim: AimPoint(target));
            return true;
        }
        Set(Intent.Escort, null, aim: AimPoint(target));
        if (companion?.Player == target && target.CurrentItem?.Base is { } held &&
            (!held.AllowHolster || held.TierFlags != ItemTierFlags.Common)) return true;
        var toward = Flat(target.Position - Player.Position);
        if (now >= cuffAfter && (toward.sqrMagnitude < .04f ||
            Vector3.Dot(Flat(Player.Camera.forward).normalized, toward.normalized) > .93f))
        {
            cuffAfter = now + DetentionPolicy.CuffInterval;
            Disarm(Player.ReferenceHub.connectionToClient, new DisarmMessage(target.ReferenceHub, true, false));
            bool success = target.IsDisarmed && target.DisarmedBy == Player;
            bool rescue = companion?.Player == target;
            Journal?.Emit("npc.detain", new { success, prisoners, rescue }, target: target);
            if (success)
            {
                if (rescue) strandsPrisoner = false;
                lastPrisoner = target.Position;
                prisonerSeenAt = now;
                lookBackUntil = 0;
                lookBackAt = now + 2f;
                Service.RecordInteraction();
            }
            else cuffRefusedUntil = now + 3f;
        }
        return true;
    }

    private Player? boundTo;
    private DoorVariant? openedBehind;
    private Vector3 openedNormal;
    private float closeBefore;
    private bool bolts, turnsBack, strandsPrisoner;
    private float panicAt, panicUntil, guardFlightUntil;
    private Vector3? lastCaptor, lastPrisoner;
    private Vector3 regroupLook, flightOrigin;
    private float captorSeenAt, prisonerSeenAt, lookBackAt, lookBackUntil;

    private void TrackOpenedDoor(DoorVariant door, float now)
    {
        if (IsAirlockDoor(door) || !door.TargetState || !strandsPrisoner && !(closesGates && area?.Room.Name == MapGeneration.RoomName.EzGateB)) return;
        openedBehind = door;
        Vector3 normal = Flat(door.transform.forward).normalized;
        openedNormal = Vector3.Dot(Player.Position - door.transform.position, normal) < 0 ? normal : -normal;
        closeBefore = now + 5f;
    }

    private void CheckDoorBehind(float now)
    {
        if (openedBehind is not { } door) return;
        if (!door || !door.TargetState || now > closeBefore || Player.IsDisarmed) { openedBehind = null; return; }
        if (Vector3.Dot(Player.Position - door.transform.position, openedNormal) < 1.25f) return;
        CloseBehind(door, openedNormal, area?.Room.Name == MapGeneration.RoomName.EzGateB, now);
        if (!door.TargetState || !panelLook.HasValue) openedBehind = null;
    }

    private void FollowCaptor(Player guard, float now)
    {
        if (boundTo != guard)
        {
            boundTo = guard;
            bool trusted = companion?.Player == guard;
            lastCaptor = trusted && partner == guard && now < partnerUntil ? partnerPosition : null;
            captorSeenAt = lastCaptor.HasValue ? companionSeenAt : now;
            bolts = !trusted && random.NextDouble() < .06f + .2f * profile.Boldness + (now < threatenUntil ? .14f : 0f);
            turnsBack = !trusted && random.NextDouble() < .2f + .42f * profile.Boldness;
            panicAt = now + profile.Range(4f, 18f);
            panicUntil = panicAt + profile.Range(4f, 9f);
        }
        bool committed = RoundParticipants.BraceletSequenceStarted(Player);
        bool visible = CanSeeTarget(guard);
        if (visible)
        {
            lastCaptor = guard.Position;
            captorSeenAt = now;
        }
        if (lastCaptor is not { } point || now > captorSeenAt + 5f + profile.Intelligence * 4f)
        {
            SearchForCaptor(now, committed);
            return;
        }
        if (bolts && now >= panicAt && now < panicUntil && !committed)
        {
            Flee(point, now);
            return;
        }
        bool rush = committed && turnsBack;
        float gap = Vector3.Distance(Player.Position, point);
        if (!visible)
        {
            if (gap > 1.3f && !RecentlyFailed(point, now)) Set(Intent.Follow, point, true);
            else SearchForCaptor(now, committed);
            return;
        }
        if (rush)
        {
            Set(Intent.Follow, point, true, aim: AimPoint(guard));
            return;
        }
        if (FollowThroughLift(point, guard)) return;
        float desired = DetentionPolicy.FollowGap(profile.SelfPreservation, profile.Boldness, now < threatenUntil);
        var radial = Flat(Player.Position - point).normalized;
        var side = Vector3.Cross(Vector3.up, radial) * profile.Bias;
        Vector3? goal = null;
        if (gap > desired + .6f)
        {
            var lane = point + radial * (desired - .5f) + side;
            goal = CanWalkDirect(Player.Position, lane, false, null) ? lane : point;
        }
        else if (gap < desired - 1.3f && area?.Room.Name != RoomName.Outside)
        {
            var step = Player.Position + radial * 1.25f + side * .65f;
            if (CanWalkDirect(Player.Position, step, false, null)) goal = step;
        }
        Set(Intent.Follow, goal, gap > desired + 1.5f, aim: AimPoint(guard));
    }

    private bool FollowThroughLift(Vector3 point, Player guard)
    {
        if (area == null) return false;
        foreach (var edge in area.Exits)
        {
            if (edge.Lift is not { IsReadyForUserInput: true } lift || lift.DestinationDoor != edge.Door) continue;
            var cabin = lift.WorldspaceBounds;
            bool inside = cabin.Contains(Player.Position);
            if (!cabin.Contains(point) && !inside) continue;
            Vector3? goal = point;
            if (cabin.Contains(point))
            {
                var center = cabin.Bounds.center;
                center.y = point.y;
                goal = inside && Flat(center - Player.Position).sqrMagnitude < 1f
                    ? null : center + edge.Door!.transform.right * profile.Bias * .75f;
            }
            Set(Intent.Follow, goal, true, aim: AimPoint(guard));
            return true;
        }
        return false;
    }

    private void SearchForCaptor(float now, bool committed)
    {
        if (now < forgetAt && visibleEnemy == null && (memory - Player.Position).sqrMagnitude > 2f &&
            !RecentlyFailed(memory, now))
        {
            Set(Intent.Follow, memory, committed, aim: memory);
            return;
        }
        if (now - captorSeenAt < 2.4f) LookAround(now);
        else Wander(now, Intent.Follow, committed);
    }

    private void MaybeCloseBehind(FacilityMap.Passage edge, float now)
    {
        if (edge.Door == null) return;
        bool gate = edge.From.Room.Name == MapGeneration.RoomName.EzGateB || edge.To.Room.Name == MapGeneration.RoomName.EzGateB;
        var outward = (edge.Across(1f) - edge.Entrance).normalized;
        CloseBehind(edge.Door, outward, gate, now);
        if (!edge.Door.TargetState || !panelLook.HasValue) return;
        openedBehind = edge.Door;
        openedNormal = outward;
        closeBefore = now + .55f;
    }

    private void CloseBehind(DoorVariant door, Vector3 outward, bool gate, float now)
    {
        if (IsAirlockDoor(door) || companion?.Player.DisarmedBy == Player) return;
        if (!Player.IsHuman || Player.IsDisarmed || !door.TargetState || door.ActiveLocks != 0 ||
            DoorIsBroken(door) || Service.Map.ReaderFor(door) != door) return;
        bool trailing = strandsPrisoner && lastPrisoner is { } seen && now - prisonerSeenAt < 3f &&
            (seen - Player.Position).sqrMagnitude < 144f && Vector3.Dot(seen - door.transform.position, outward) < -.3f;
        if (!trailing && !(gate && closesGates)) return;
        if (!InteractableCollider.AllInstances.TryGetValue(door, out var buttons)) return;
        foreach (var button in buttons)
        {
            if (!PressControl(button.Value)) continue;
            if (!door.TargetState && trailing)
            {
                flightOrigin = lastPrisoner!.Value;
                guardFlightUntil = now + 9f;
                strandsPrisoner = false;
            }
            return;
        }
    }

    private bool EscortPrisoner(float now)
    {
        if (!Service.Scene.Any(p => p.IsAlive && p.DisarmedBy == Player)) return false;
        if (!RegroupWithPrisoners(now)) EscapeOrLoot(now, false, Intent.Escort);
        return true;
    }

    private bool RegroupWithPrisoners(float now)
    {
        Player? trailing = null;
        float farthest = -1;
        bool linked = false;
        bool atCrossing = area?.Room.Name is RoomName.LczCheckpointA or RoomName.LczCheckpointB or
            RoomName.HczCheckpointA or RoomName.HczCheckpointB or RoomName.HczCheckpointToEntranceZone or
            RoomName.EzGateA or RoomName.EzGateB;
        foreach (var other in Service.Scene)
        {
            if (!other.IsAlive || other.DisarmedBy != Player) continue;
            linked = true;
            if (!CanSeeTarget(other)) continue;
            float distance = (other.Position - Player.Position).sqrMagnitude;
            if (RoundParticipants.BraceletSequenceStarted(other))
            {
                if (distance < 144f)
                {
                    flightOrigin = other.Position;
                    guardFlightUntil = now + 1.8f;
                    Flee(other.Position, now);
                    return true;
                }
                continue;
            }
            if (distance > farthest) (trailing, farthest) = (other, distance);
        }
        if (!linked) { lastPrisoner = null; return false; }
        if (now < guardFlightUntil) { Flee(flightOrigin, now); return true; }
        if (trailing != null)
        {
            lastPrisoner = trailing.Position;
            prisonerSeenAt = now;
            bool waiting = now < lookBackUntil;
            if (!DetentionPolicy.Regroup(Mathf.Sqrt(farthest), atCrossing, waiting, now < threatenUntil ? 3f : 0f))
            {
                lookBackUntil = 0;
                lookBackAt = now + (atCrossing ? 1.2f : 3f);
                return false;
            }
            if (!waiting && now < lookBackAt && farthest < 144f) return false;
            if (!waiting)
            {
                lookBackUntil = now + profile.Range(1.2f, 2.6f);
                lookBackAt = lookBackUntil + 2.5f;
            }
            regroupLook = AimPoint(trailing);
            Set(Intent.Escort, farthest > 144f && !RecentlyFailed(trailing.Position, now) ? trailing.Position : null,
                farthest > 144f, aim: regroupLook);
            return true;
        }
        if (now >= lookBackAt)
        {
            lookBackAt = now + (atCrossing ? profile.Range(2.5f, 4f) : profile.Range(4f, 8f));
            lookBackUntil = now + profile.Range(.8f, 1.6f);
            Vector3 eye = Player.Camera.position;
            regroupLook = lastPrisoner is { } seen && now - prisonerSeenAt < 6f && ClearLine(eye, seen)
                ? seen : eye - Flat(Player.Camera.forward).normalized * 2f + Player.Camera.right * profile.Bias;
        }
        if (now < lookBackUntil)
        {
            Set(Intent.Escort, null, aim: regroupLook);
            return true;
        }
        return false;
    }
}

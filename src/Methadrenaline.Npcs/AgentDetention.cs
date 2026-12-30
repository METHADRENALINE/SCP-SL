using System;
using System.Linq;
using HarmonyLib;
using Interactables;
using Interactables.Interobjects.DoorUtils;
using InventorySystem.Disarming;
using InventorySystem.Items;
using LabApi.Features.Wrappers;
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
        if (item.Base is not IDisarmingItem { AllowDisarming: true } || risksRelease) return true;
        if (!Service.Scene.Any(p => p.IsAlive && p.DisarmedBy == Player)) return true;
        return Player.Items.Any(other => other.Serial != item.Serial &&
            other.Base is IDisarmingItem { AllowDisarming: true });
    }

    private bool TryDetain(float now)
    {
        if (now < cuffRefusedUntil || Player.Team != Team.FoundationForces || !prefersDetention || Player.IsDisarmed ||
            RoundParticipants.Mode is "escort" or "hideandseek" or "paravoz" ||
            visibleEnemy is not { Role: RoleTypeId.ClassD, IsDisarmed: false } target ||
            observationStart > now || RoundParticipants.IsCouncilAgent(Player) ||
            !CanSeeTarget(target) || ArmedPrisoner(target)) return false;
        var tool = Player.CurrentItem?.Base is IDisarmingItem { AllowDisarming: true }
            ? Player.CurrentItem : Player.Items.FirstOrDefault(item => item.Base is IDisarmingItem { AllowDisarming: true });
        if (tool == null) return false;
        if (!Equip(tool, now)) return true;
        if (!DisarmedPlayers.CanStartDisarming(Player.ReferenceHub, target.ReferenceHub)) return false;

        if ((Player.Position - target.Position).sqrMagnitude > 7)
        {
            Set(Intent.Escort, target.Position, true, aim: AimPoint(target));
            return true;
        }
        Set(Intent.Escort, null, aim: AimPoint(target));
        if (now >= cuffAfter)
        {
            cuffAfter = now + .65f;
            Disarm(Player.ReferenceHub.connectionToClient, new DisarmMessage(target.ReferenceHub, true, false));
            Journal?.Emit("npc.detain", new { success = target.IsDisarmed }, target: target);
            if (target.IsDisarmed) Service.RecordInteraction();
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
            lastCaptor = null;
            captorSeenAt = now;
            bolts = random.NextDouble() < .06f + .2f * profile.Boldness + (now < threatenUntil ? .14f : 0f);
            turnsBack = random.NextDouble() < .2f + .42f * profile.Boldness;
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
        var behind = point - Flat(guard.Camera.forward).normalized * 2f + guard.Camera.right * profile.Bias * .5f;
        Set(Intent.Follow, rush ? point : gap < 2.7f ? null : behind, rush || gap > 4f, aim: AimPoint(guard));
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
        if (IsAirlockDoor(door)) return;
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
        foreach (var other in Service.Scene)
        {
            if (!other.IsAlive || other.DisarmedBy != Player) continue;
            linked = true;
            if (!CanSeeTarget(other)) continue;
            float distance = (other.Position - Player.Position).sqrMagnitude;
            if (distance > farthest) (trailing, farthest) = (other, distance);
        }
        if (!linked) { lastPrisoner = null; return false; }
        if (trailing != null)
        {
            lastPrisoner = trailing.Position;
            prisonerSeenAt = now;
            lookBackUntil = 0;
            lookBackAt = now + 3f;
            if (now < guardFlightUntil) { Flee(trailing.Position, now); return true; }
            if (farthest <= 81f) return false;
            Set(Intent.Escort, trailing.Position, true, aim: AimPoint(trailing));
            return true;
        }
        if (now < guardFlightUntil && lastPrisoner is { } left) { Flee(left, now); return true; }
        if (now >= lookBackAt)
        {
            lookBackAt = now + profile.Range(4f, 8f);
            lookBackUntil = now + profile.Range(.8f, 1.6f);
        }
        if (now < lookBackUntil)
        {
            Vector3 eye = Player.Camera.position;
            var look = lastPrisoner is { } seen && now - prisonerSeenAt < 6f
                ? seen : eye + Player.Camera.right * profile.Bias;
            Set(Intent.Escort, null, aim: look);
            return true;
        }
        return false;
    }
}

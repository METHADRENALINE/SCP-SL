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

    private static bool ArmedPrisoner(Player player) =>
        player.Items.Any(item => UsefulLoot.Category(item.Type) is ItemCategory.Firearm or ItemCategory.SpecialWeapon);

    private bool TryDetain(float now)
    {
        if (now < cuffRefusedUntil || Player.Team != Team.FoundationForces || !prefersDetention || Player.IsDisarmed ||
            RoundParticipants.Mode is "escort" or "hideandseek" or "paravoz" ||
            visibleEnemy is not { Role: RoleTypeId.ClassD, IsDisarmed: false } target ||
            observationStart > now || RoundParticipants.IsCouncilAgent(Player) ||
            RoundParticipants.IsCouncilAgent(target) || ArmedPrisoner(target)) return false;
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

    private void TrackOpenedDoor(DoorVariant door, float now)
    {
        if (!door.TargetState || !strandsPrisoner && !(closesGates && area?.Room.Name == MapGeneration.RoomName.EzGateB)) return;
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
        openedBehind = null;
    }

    private void FollowCaptor(Player guard, float now)
    {
        if (boundTo != guard)
        {
            boundTo = guard;
            bolts = random.NextDouble() < .16;
            turnsBack = random.NextDouble() < .45;
            panicAt = now + profile.Range(4f, 18f);
            panicUntil = panicAt + profile.Range(4f, 9f);
        }
        bool committed = RoundParticipants.BraceletSequenceStarted(Player);
        if (bolts && now >= panicAt && now < panicUntil && !committed)
        {
            Flee(guard.Position, now);
            return;
        }
        bool rush = committed && turnsBack;
        float gap = Vector3.Distance(Player.Position, guard.Position);
        var behind = guard.Position - guard.Camera.forward * 2f + guard.Camera.right * profile.Bias * .5f;
        Set(Intent.Follow, rush ? guard.Position : gap < 2.7f ? null : behind, rush || gap > 4f, aim: guard.Position);
    }

    private void MaybeCloseBehind(FacilityMap.Passage edge, float now)
    {
        if (edge.Door == null) return;
        CloseBehind(edge.Door, (edge.Across(1f) - edge.Entrance).normalized,
            edge.From.Room.Name == MapGeneration.RoomName.EzGateB || edge.To.Room.Name == MapGeneration.RoomName.EzGateB, now);
    }

    private void CloseBehind(DoorVariant door, Vector3 outward, bool gate, float now)
    {
        if (!Player.IsHuman || Player.IsDisarmed || !door.TargetState || door.ActiveLocks != 0 ||
            DoorIsBroken(door) || Service.Map.ReaderFor(door) != door) return;
        Player? trailing = null;
        if (strandsPrisoner)
            foreach (var p in Service.Scene)
                if (p.IsAlive && p.DisarmedBy == Player && (p.Position - Player.Position).sqrMagnitude < 144f &&
                    Vector3.Dot(p.Position - door.transform.position, outward) < -.3f)
                { trailing = p; break; }
        if (trailing == null && !(gate && closesGates)) return;
        if (!InteractableCollider.AllInstances.TryGetValue(door, out var buttons)) return;
        foreach (var button in buttons)
        {
            if (!CanReach(button.Value)) continue;
            door.ServerInteract(Player.ReferenceHub, button.Key);
            if (!door.TargetState && trailing != null)
            {
                guardFlightUntil = now + 9f;
                strandsPrisoner = false;
            }
            return;
        }
    }

    private bool EscortPrisoner(float now)
    {
        foreach (var other in Service.Scene)
        {
            if (!other.IsAlive || other.DisarmedBy != Player) continue;
            float distance = (other.Position - Player.Position).sqrMagnitude;
            if (now < guardFlightUntil) { Flee(other.Position, now); return true; }
            if (distance > 81f)
            {
                Set(Intent.Escort, other.Position, aim: AimPoint(other));
                return true;
            }
            EscapeOrLoot(now, false, Intent.Escort);
            return true;
        }
        return false;
    }
}

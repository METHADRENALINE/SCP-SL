using System;
using System.Linq;
using HarmonyLib;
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
            observationStart > now || ArmedPrisoner(target)) return false;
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

    private bool EscortPrisoner(float now)
    {
        foreach (var other in Service.Scene)
        {
            if (!other.IsAlive || other.DisarmedBy != Player) continue;
            float distance = (other.Position - Player.Position).sqrMagnitude;
            if (distance > 81f && other.Room?.Base == Player.Room?.Base)
            {
                Set(Intent.Escort, other.Position, aim: AimPoint(other));
                return true;
            }
            if (distance <= 225f || other.Room?.Base == Player.Room?.Base)
            {
                EscapeOrLoot(now, false, Intent.Escort);
                return true;
            }
        }
        return false;
    }
}

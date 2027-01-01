using System.Collections.Generic;
using HarmonyLib;
using InventorySystem.Disarming;
using InventorySystem.Items;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using PlayerRoles;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly Dictionary<Player, (int Captor, int Prisoner)> arrests = new();
    private Player? approachingSuspect, cuffingSuspect;
    private float arrestUntil;

    private void ForgetArrest(Player? subject = null)
    {
        if (subject == null) arrests.Clear();
        else arrests.Remove(subject);
        if (subject == null || subject == approachingSuspect) approachingSuspect = null;
        if (subject == null || subject == cuffingSuspect) cuffingSuspect = null;
    }

    private bool TryArrestSuspect(Player subject, float now)
    {
        if (now < cuffRefusedUntil || now < guardFlightUntil || now < threatenUntil ||
            !subject.IsHuman || subject == Player || WeaponDrawn(subject) ||
            subject.CurrentItem?.Base is { } held && (!held.AllowHolster || held.TierFlags != ItemTierFlags.Common))
            return false;

        float distance = Vector3.Distance(Player.Position, subject.Position);
        if (distance > 5f + 4f * profile.Boldness) return false;
        int prisoners = 0;
        foreach (var entry in DisarmedPlayers.Entries)
            if (entry.Disarmer == Player.NetworkId) prisoners++;
        if (!DetentionPolicy.CanAdd(prisoners, distance, Player.Health / Player.MaxHealth,
                false, profile.Boldness, profile.SelfPreservation)) return false;

        if (approachingSuspect != subject)
        {
            approachingSuspect = subject;
            arrestUntil = now + profile.Range(3f, 5f);
        }
        else if (now >= arrestUntil)
        {
            approachingSuspect = null;
            cuffRefusedUntil = now + 3f;
            return false;
        }

        cuffingSuspect = subject;
        try
        {
            bool engaged = Cuff(subject, distance, prisoners, now);
            if (cuffingSuspect == subject && subject.DisarmedBy == Player)
            {
                arrests[subject] = (Player.LifeId, subject.LifeId);
                approachingSuspect = null;
            }
            else if (!engaged || now < cuffRefusedUntil) approachingSuspect = null;
            return engaged;
        }
        finally
        {
            cuffingSuspect = null;
        }
    }

    private bool PermitsArrest(Player subject)
    {
        if (cuffingSuspect == subject) return true;
        if (!arrests.TryGetValue(subject, out var lives)) return false;
        if (lives.Captor == Player.LifeId && lives.Prisoner == subject.LifeId)
            foreach (var entry in DisarmedPlayers.Entries)
                if (entry.Disarmer == Player.NetworkId && entry.DisarmedPlayer == subject.NetworkId) return true;
        arrests.Remove(subject);
        return false;
    }

    [HarmonyPatch(typeof(HumanRole), nameof(HumanRole.AllowDisarming))]
    private static class SuspectDisarming
    {
        [HarmonyPriority(Priority.Last)]
        private static bool Prefix(HumanRole __instance, ReferenceHub __0, ref bool __result)
        {
            if (__0 == null || NpcPlugin.Instance?.Service.Find(__0) is not { } actor ||
                RoundParticipants.Mode is not ("plain" or "blackout") || __instance.Team.GetFaction() != __0.GetFaction() ||
                !__instance.TryGetOwner(out var hub) || hub == __0 ||
                LabApi.Features.Wrappers.Player.Get(hub) is not { } subject || !actor.PermitsArrest(subject)) return true;
            __result = !hub.interCoordinator.AnyBlocker(BlockedInteraction.BeDisarmed);
            return false;
        }
    }
}

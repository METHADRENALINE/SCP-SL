using System;
using System.Collections.Generic;
using System.Linq;
using Interactables.Interobjects;
using LabApi.Features.Wrappers;
using Methadrenaline.Server.Core;
using UnityEngine;

namespace Methadrenaline.Server;

public static class RoundParticipants
{
    private static readonly HashSet<Player> Additional = new();

    public static bool Register(Player player) =>
        !player.IsDestroyed && player.IsNpc && !player.IsDummy && Additional.Add(player);

    public static void Unregister(Player player) => Additional.Remove(player);

    public static bool IsRegistered(Player player) => Additional.Contains(player);

    public static event Action<Player, Vector3>? HeardInHunt;

    internal static void ReportHuntSound(Player hunter, Vector3 position) =>
        HeardInHunt?.Invoke(hunter, position);

    internal static bool IsHumanClient(Player player) =>
        !player.IsHost && !player.IsNpc && !player.IsDummy && player.IsReady;

    internal static IEnumerable<Player> ConnectedPlayers => Player.List.Where(IsHumanClient);

    internal static IEnumerable<Player> All => Player.List.Where(player =>
        IsHumanClient(player) || Additional.Contains(player) && !player.IsDestroyed);

    public static string Mode => ServerPlugin.Instance?.PerkRounds?.Policy.Mode is { } mode
        ? ModeVotePolicy.Id(mode) : "plain";

    public static bool IsSiteMap(ItemType type, ushort serial) => ServerPlugin.Instance?.SiteMaps?.IsMap(type, serial) == true;

    public static bool HasPerks => ServerPlugin.Instance?.PerkRounds?.Policy.HasPerks == true;
    public static bool BlackoutActive => ServerPlugin.Instance?.Blackout.Dark == true;
    public static bool HuntStarted => ServerPlugin.Instance?.HideAndSeek.Hunting == true;
    public static bool AllowsHuntElevator(ElevatorGroup group) => ServerPlugin.Instance?.HideAndSeek.AllowsElevator(group) == true;
    public static bool IsHunter(Player player) => ServerPlugin.Instance?.HideAndSeek.IsHunter(player) == true;
    public static bool IsCarrier(Player player) => ServerPlugin.Instance?.Paravoz?.IsParavoz(player) == true;
    public static bool IsCarrierIsolated(Player player) => ServerPlugin.Instance?.Paravoz?.WaitingCarrier == player;
    public static bool IsCarrierHunter(Player player) => ServerPlugin.Instance?.Paravoz?.IsHunter(player) == true;
    public static bool BraceletSequenceStarted(Player prisoner) => ServerPlugin.Instance?.Bracelets?.IsCommitted(prisoner) == true;
    public static bool IsEscortGuard(Player player) => ServerPlugin.Instance?.Escort.IsGuard(player) == true;
}

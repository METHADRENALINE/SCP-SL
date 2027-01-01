using System;
using System.Collections.Generic;
using System.Linq;
using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using Methadrenaline.Server.Core;
using SwiftArcadeMode.Features;
using UnityEngine;

namespace Methadrenaline.Server;

public static class RoundParticipants
{
    private static readonly HashSet<Player> Additional = new();

    public static string LanguageCode(Player player) => Localizer.Current?.Language(player.ReferenceHub) switch
    {
        ServerLanguage.Russian => "ru",
        ServerLanguage.Ukrainian => "uk",
        _ => "en"
    };

    public static bool Register(Player player) =>
        !player.IsDestroyed && player.IsNpc && !player.IsDummy && Additional.Add(player);

    public static void Unregister(Player player) => Additional.Remove(player);

    public static bool IsRegistered(Player player) => Additional.Contains(player);

    public static event Action<Player, Vector3>? HeardInHunt;
    public static event Func<Player, float, float>? HuntHearingRange;
    internal static float HuntRange(Player hunter, float range) => HuntHearingRange?.Invoke(hunter, range) ?? range;
    public static event Action<Player, float>? Sneezed;

    internal static void ReportSneeze(Player source, float radius) => Sneezed?.Invoke(source, radius);

    internal static void ReportHuntSound(Player hunter, Vector3 position) =>
        HeardInHunt?.Invoke(hunter, position);

    internal static bool IsHumanClient(Player player) =>
        !player.IsHost && !player.IsNpc && !player.IsDummy && player.IsReady;

    internal static IEnumerable<Player> ConnectedPlayers => Player.List.Where(IsHumanClient);
    internal static bool NpcsOnly => Additional.Count != 0 && !ConnectedPlayers.Any() && All.Any();

    internal static IEnumerable<Player> All => Player.List.Where(player =>
        IsHumanClient(player) || Additional.Contains(player) && !player.IsDestroyed);

    public static string Mode => ServerPlugin.Instance?.PerkRounds?.Policy.Mode is { } mode
        ? ModeVotePolicy.Id(mode) : "plain";

    public static bool IsSiteMap(ItemType type, ushort serial) => ServerPlugin.Instance?.SiteMaps?.IsMap(type, serial) == true;

    public static bool HasPerks => ServerPlugin.Instance?.PerkRounds?.Policy.HasPerks == true;
    public static bool HasLockPicker(Player player) => HasPerks && !player.IsDisarmed &&
        player.TryGetPerkInventory(out var inventory) && inventory.HasPerk(typeof(LockPickerPerk));
    public static bool CanPickLock(Player player, DoorVariant door) =>
        HasLockPicker(player) && Door.Get(door) is { } wrapper && LockPickerPerk.Allows(wrapper);
    public static bool IsCouncilAgent(Player player) => ServerPlugin.Instance?.Modifiers.IsAgent(player) == true;
    public static int? CouncilTimeLeft(Player player) => ServerPlugin.Instance?.Modifiers.TimeLeft(player);
    public static bool HasShelleyVirus(Player player) => ServerPlugin.Instance?.Modifiers.Infected(player) == true;
    public static bool HasSymptoms(Player player) => ServerPlugin.Instance?.Modifiers.Symptomatic(player) == true;
    public static bool NextCarrierTrack(Player player) =>
        IsRegistered(player) && IsCarrier(player) && ServerPlugin.Instance?.Paravoz?.Presentation.NextTrack(player) == true;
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

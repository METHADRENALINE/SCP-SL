using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using LabApi.Features.Wrappers;
using MapGeneration;
using Methadrenaline.Server;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using SwiftArcadeMode.Features;
using SwiftArcadeMode.Features.Humans.Perks;
using SwiftArcadeMode.Features.SCPs.Upgrades;
using UnityEngine;

namespace Methadrenaline.Npcs;

public static class NpcObserver
{
    public static event Action<Player, string, Player?, Vector3?, object?>? Trace;

    internal static bool Listening => Trace != null;

    internal static void Emit(Player actor, string kind, Player? target, Vector3? point, object? data)
    {
        try { Trace?.Invoke(actor, kind, target, point, data); }
        catch (Exception) { }
    }

    public static object? Describe(Player player, Func<Player, int> number, Func<Vector3, int> room)
    {
        if (player == null || player.IsDestroyed || !player.IsAlive || !RoundParticipants.IsRegistered(player)) return null;
        return NpcPlugin.Instance?.Service?.Find(player.ReferenceHub)?.Describe(number, room);
    }
}

internal sealed partial class Agent
{
    internal object Describe(Func<Player, int> number, Func<Vector3, int> room)
    {
        int Unit(Player? other) => other is { IsDestroyed: false, IsAlive: true } && RoundParticipants.IsRegistered(other)
            ? number(other) : 0;
        float now = Time.realtimeSinceStartup;
        var friend = decision switch
        {
            nameof(TryFollow) => partner,
            nameof(FollowCaptor) => boundTo,
            nameof(TryPerkAid) => patient,
            _ => null
        };
        var zones = new string[learnedZones.Count];
        int i = 0;
        foreach (var zone in learnedZones) zones[i++] = zone.ToString();
        return new
        {
            intent = Intent.ToString(),
            action = Activity(now),
            movement = Movement(),
            enemy = Unit(visibleEnemy),
            ally = Unit(friend),
            destination = Goal is { } goal ? room(goal) : 0,
            distance = Goal is { } point ? Math.Round(Vector3.Distance(Player.Position, point), 1) : (double?)null,
            stalled = stuckSince > 0 && Goal.HasValue && !ridingLift ? Math.Max(0, (int)(now - stuckSince)) : 0,
            memory = new
            {
                rooms = visited.Count, crossings = RoomsCrossed, generators = seenGenerators.Count,
                zones, facts = Memories(now)
            },
            traits = new
            {
                boldness = Mathf.RoundToInt(profile.Boldness * 100),
                curiosity = Mathf.RoundToInt(profile.Curiosity * 100),
                intelligence = Mathf.RoundToInt(profile.Intelligence * 100),
                selfPreservation = Mathf.RoundToInt(profile.SelfPreservation * 100),
                reactionMs = Mathf.RoundToInt(profile.Reaction * 1000),
                aimError = Math.Round(profile.AimError, 2),
                preferences = Preferences()
            },
            perks = ActivePerks()
        };
    }

    private string Movement()
    {
        if (Player.RoleBase is not IFpcRole fpc || !fpc.FpcModule.ModuleReady) return "Stationary";
        if (ridingLift && passage?.Lift is { IsReadyForUserInput: false }) return "Riding the lift";
        if (crossing) return "Crossing a doorway";
        if (Input.sqrMagnitude < .01f) return "Stationary";
        return fpc.FpcModule.CurrentMovementState.ToString();
    }

    private string Activity(float now)
    {
        if (Player.Role == RoleTypeId.Scp079) return "Monitoring cameras";
        if (waitingForGlass) return "Waiting for glass to break";
        if (decision is nameof(TryInspectCandyLab) or nameof(CrossCandyDoor)) return "Checking the candy lab";
        if (decision == nameof(TryCandyBowl)) return "Taking candy from SCP 330";
        if (decision == nameof(ClaimCheckpoint)) return "Claiming a shop";
        if (panelLook.HasValue) return ridingLift ? "Selecting a floor" : "Calling a lift";
        if (grenadePrimed) return "Preparing a grenade";
        if (readingZone.HasValue) return "Studying the map";
        if (Intent == Intent.Objective)
            return decision switch
            {
                nameof(TryTuneGun) => "Modifying a weapon",
                nameof(TryGenerator) => Player.IsSCP ? "Disabling a generator" : "Activating a generator",
                nameof(TryBreakRecontainmentGlass) => "Breaking the containment glass",
                nameof(TryRefine) or nameof(WaitForRefinement) or nameof(OperateRefiner) or nameof(WorkWithRefinementGroup) =>
                    Service.Refinement.Find(this) is { Submitted: true, IsCard: true }
                        ? Service.Refinement.Collecting(this) ? "Collecting the upgraded card" : "Upgrading a card in SCP 914"
                        : Service.Refinement.Collecting(this) ? "Collecting the upgraded item" : "Upgrading an item in SCP 914",
                nameof(TryWarhead) or nameof(FollowPassage) or nameof(WalkSurface) or nameof(TryScoutRoom) => "Attempting to start the warhead",
                _ => ""
            };
        return decision switch
        {
            nameof(TryLoot) when supplies is { IsDestroyed: false } target => LootName(target),
            nameof(TryLocker) => "Opening a locker",
            nameof(FollowPassage) when Intent == Intent.Loot => "Heading to the armory",
            nameof(FollowPassage) when travel != null && travel == passage && travelZone != area?.Room.Zone => travelZone switch
            {
                FacilityZone.LightContainment => "Heading to Light Containment",
                FacilityZone.HeavyContainment => "Heading to Heavy Containment",
                FacilityZone.Entrance => "Heading to Entrance",
                FacilityZone.Surface => "Heading to the surface",
                _ => ""
            },
            nameof(SweepForSupplies) or nameof(TryScoutRoom) => "Checking the room for supplies",
            nameof(TryHeal) or nameof(TryUseAid) or nameof(MoveDuringTreatment) => "Recovering health",
            nameof(TryCandy) => "Eating candy",
            nameof(TryPerkAid) => "Treating a teammate",
            nameof(TryPerkGrenade) => "Preparing a grenade",
            nameof(TryReprisal) => "Returning friendly fire",
            nameof(HoldFiringLine) => "Aiming down sights",
            nameof(TryDetain) => "Detaining a prisoner",
            nameof(FollowCaptor) => "Keeping up with the guard",
            nameof(WaitInTower) => "Waiting for the hunt",
            nameof(Flee) when Cries.Fleeing(now) => "Avoiding SCP 096",
            nameof(PlanScpAbility) when Player.Role == RoleTypeId.Scp0492 && Goal.HasValue => "Answering the doctor’s call",
            nameof(PlanScpAbility) or nameof(WorkOnBody) when Player.Role == RoleTypeId.Scp0492 => "Feeding on a body",
            nameof(PlanScpAbility) or nameof(WorkOnBody) when Player.Role == RoleTypeId.Scp049 => "Reviving a body",
            nameof(WorkOnBody) when Player.Role == RoleTypeId.Scp3114 => "Taking a disguise",
            _ when Intent == Intent.Search && Goal == memory && now < forgetAt => "Checking the last contact",
            _ when evacuating => "Evacuating the zone",
            _ => ""
        };
    }

    private static string LootName(Pickup item)
    {
        if (RoundParticipants.IsSiteMap(item.Type, item.Serial)) return "Site 02 map";
        if (item.Type == ItemType.Coin && RoundParticipants.HasPerks && PerkSpawner.PerkPickups.TryGetValue(item.Serial, out var perk))
            return PlainName(perk.Profile.Name);
        string name = item.Type.ToString();
        if (name.StartsWith("Gun", StringComparison.Ordinal)) name = name.Substring(3);
        return Regex.Replace(name, "([a-z])([A-Z])", "$1 $2");
    }

    private List<string> Memories(float now)
    {
        var facts = new List<string>();
        if (knownEvacuation.HasValue) facts.Add("Evacuation point located");
        if (observed914 != null) facts.Add("SCP 914 located");
        foreach (var thief in knownCardThieves) facts.Add($"Saw NPC {thief.UnitNumber:00} steal a card at SCP 914");
        if (sawComputer) facts.Add("Active camera spotted");
        if (sawLever) facts.Add("Warhead lever located");
        if (sawPanel) facts.Add("Warhead panel located");
        if (Cries.Remembered && Player.IsHuman) facts.Add("Remembers SCP 096");
        if (now < forgetAt && visibleEnemy == null) facts.Add("Recent contact");
        return facts;
    }

    private List<string> Preferences()
    {
        var preferences = new List<string>();
        if (!Player.IsHuman) return preferences;
        if (Player.Role is RoleTypeId.ClassD or RoleTypeId.Scientist)
        {
            preferences.Add(cardGoal switch
            {
                CardGoal.O5 => "Seeks an O5 card",
                CardGoal.Gate => "Seeks gate access",
                _ => "Seeks checkpoint access"
            });
            if (fightsRivalCivilians) preferences.Add("Attacks rival civilians");
        }
        if (likesRefining) preferences.Add("Favors SCP 914");
        if (StealsRefinedCards) preferences.Add("Steals upgraded cards");
        if (Player.Team == Team.FoundationForces && prefersDetention) preferences.Add("Prefers arrests");
        if (Soldier && alternateGate) preferences.Add("Takes the other gate");
        if (tunesWeapons) preferences.Add("Modifies weapons");
        if (seeksWeapon) preferences.Add("Prioritizes weapons");
        if (willArmWarhead) preferences.Add("Willing to arm the warhead");
        if (closesGates) preferences.Add("Closes gates");
        if (jumpsRailings) preferences.Add("Jumps railings");
        if (perkPreference?.Selective == true) preferences.Add("Only takes Epic perks or better");
        return preferences;
    }

    private static string PlainName(string name) =>
        string.IsNullOrEmpty(name) ? "" : name.IndexOf('<') < 0 ? name : Regex.Replace(name, "<[^>]*>", "").Trim();

    private List<string> ActivePerks()
    {
        var perks = new List<string>();
        if (RoundParticipants.HasPerks && PerkManager.Inventories.TryGetValue(Player, out var inventory))
            foreach (var perk in inventory.Perks)
                perks.Add(perk is UpgradePathPerkBase path
                    ? $"{PlainName(path.PathName)} · {path.Progress + 1}/{path.AllUpgrades.Length}"
                    : PlainName(perk.Name));
        return perks;
    }
}

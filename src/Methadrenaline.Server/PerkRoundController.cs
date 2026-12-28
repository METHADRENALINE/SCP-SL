using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.WarheadEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using MapGeneration;
using MEC;
using Methadrenaline.Server.Core;
using PlayerRoles;
using SwiftArcadeMode.Features;
using SwiftArcadeMode.Features.Game.Modes;
using SwiftArcadeMode.Features.Humans.Perks;
using SwiftArcadeMode.Features.Humans.Perks.Content.Gambler;
using SwiftArcadeMode.Features.Humans.Perks.Content.Shopkeeper;
using SwiftArcadeMode.Features.Humans.Perks.Crafting;
using SwiftArcadeMode.Features.Scoring;
using SwiftArcadeMode.Features.SCPs.Upgrades;
using SwiftArcadeMode.Features.ServerSpecificSettings;
using SwiftArcadeMode.Utils.Deployable;
using SwiftArcadeMode.Utils.Effects;
using SwiftArcadeMode.Utils.Projectiles;
using UserSettings.ServerSpecific;
using ArcadeCore = SwiftArcadeMode.Core;
using Logger = LabApi.Features.Console.Logger;

namespace Methadrenaline.Server;

internal sealed class PerkRoundController : IDisposable
{
    internal const string DisabledMessage = "This round has no perks.";
    internal const ushort AnnouncementDuration = 10;
    private readonly ArcadeCore arcade;
    private readonly Random random = new();
    internal PerkRoundPolicy Policy { get; } = new();
    internal bool Active { get; private set; }
    internal int Epoch { get; private set; }
    internal bool Cleaning { get; private set; }
    private bool disposed;
    private bool upstreamEnabled = true;
    private bool spawnedOnDetonation;
    private bool spawnedOnDecontamination;
    internal CommunityRoundMode? NextMode { get; set; }
    internal string Status => $"perks={(Policy.HasPerks.HasValue ? Policy.HasPerks.Value ? "on" : "off" : "waiting")}; arcade_active={Active}; perk_pickups={PerkSpawner.PerkPickups.Count}; arcade_handlers={ArcadeSubscriptions.Count()}";

    internal PerkRoundController()
    {
        arcade = ArcadeCore.Instance ?? throw new InvalidOperationException("SwiftArcade must be loaded before METHADRENALINE.");
        if (arcade.Version != new Version(2, 4, 0)) throw new InvalidOperationException("The round integration requires SwiftArcade 2.4.0.");
    }

    internal void Initialize()
    {
        Suspend();
        ArcadeContentPolicy.Apply();
    }

    private CommunityRoundMode? prepared;
    private bool preparedPerks;
    internal bool RoundHasPerks => Policy.HasPerks ?? preparedPerks;
    internal CommunityRoundMode PrepareMode()
    {
        if (Policy.Mode is { } activeMode) return activeMode;
        if (prepared is { } pending) return pending;
        var count = EventDirector.Participants.Count();
        var voting = ServerPlugin.Instance?.ModeVoting;
        var mode = voting?.SelectedMode() ?? (RoundParticipants.NpcsOnly
            ? CommunityRoundMode.Perks : NextMode ?? ModeVotePolicy.RandomMode(count, random.Next));
        preparedPerks = voting?.SelectedPerks ?? (mode == CommunityRoundMode.Perks ||
            !NextMode.HasValue && ModeVotePolicy.AllowsPerks(mode) && random.Next(2) == 1);
        if (mode == CommunityRoundMode.Perks) mode = CommunityRoundMode.Plain;
        NextMode = null;
        if (mode == CommunityRoundMode.HideAndSeek && EventDirector.Participants.Count(p => PlayerRoles.RoleAssign.RoleAssigner.CheckPlayer(p.ReferenceHub)) < 2 ||
            mode == CommunityRoundMode.Paravoz && count < 2 ||
            mode == CommunityRoundMode.Escort && EventDirector.Participants.Count(p => PlayerRoles.RoleAssign.RoleAssigner.CheckPlayer(p.ReferenceHub)) < ModeVotePolicy.EscortMinimum)
            mode = CommunityRoundMode.Plain;
        if (mode == CommunityRoundMode.HideAndSeek && ServerPlugin.Instance?.HideAndSeek.Plan() != true)
            mode = CommunityRoundMode.Plain;
        prepared = mode;
        return mode;
    }

    internal void BeginRound()
    {
        if (disposed || Policy.HasPerks.HasValue) return;
        Epoch++;
        var mode = Policy.BeginMode(PrepareMode, () => preparedPerks);
        if (Policy.HasPerks == true) Resume(); else Suspend();
        Logger.Info("[METHADRENALINE] Round mode=" + ModeVotePolicy.Label(mode) + "; discord_voting=" + (ServerPlugin.Instance?.ModeVoting != null) + "; " + Status);
    }

    internal void Announce()
    {
        int epoch = Epoch;
        Timing.CallDelayed(0.35f, () =>
        {
            if (disposed || epoch != Epoch || !Policy.HasPerks.HasValue || !Round.IsRoundInProgress) return;
            LabApi.Features.Wrappers.Server.SendBroadcast(Policy.Message, AnnouncementDuration, Broadcast.BroadcastFlags.Normal, true);
        });
    }

    internal void Reset()
    {
        Suspend();
        prepared = null;
        Policy.Reset();
    }

    internal bool IsCurrent(int epoch) => !disposed && Active && epoch == Epoch;

    private bool MapSpawningAllowed => Active && PerkSpawner.AllowSpawn && !RoundRestarting.RoundRestart.IsRoundRestarting;

    internal bool CanSpawnPerkIn(FacilityZone zone) =>
        zone == FacilityZone.Surface || (!(spawnedOnDetonation || Warhead.IsDetonated) &&
            (zone != FacilityZone.LightContainment || !(spawnedOnDecontamination || Decontamination.IsDecontaminating)));

    internal void ScpKilled(PlayerDeathEventArgs ev)
    {
        if (MapSpawningAllowed && ev.OldRole is not (RoleTypeId.Scp079 or RoleTypeId.Scp0492) && ev.OldRole.GetTeam() == Team.SCPs &&
            ev.Attacker != null && ev.Attacker != ev.Player)
            PerkSpawner.SpawnPerks();
    }

    internal void WarheadDetonated(WarheadDetonatedEventArgs _)
    {
        if (!MapSpawningAllowed || spawnedOnDetonation) return;
        spawnedOnDetonation = true;
        PerkRoomSpawnPatch.SpawnAfterDetonation();
    }

    internal void LightContainmentClosed()
    {
        if (!MapSpawningAllowed || spawnedOnDecontamination) return;
        spawnedOnDecontamination = true;
        PerkSpawner.SpawnPerks();
    }

    internal bool TrySpawnPerks(bool replace, out string response)
    {
        if (!Round.IsRoundInProgress || RoundRestarting.RoundRestart.IsRoundRestarting)
        {
            response = replace ? "Perk respawn requires an active round." : "Perk spawning requires an active round.";
            return false;
        }
        if (!Active || !PerkSpawner.AllowSpawn)
        {
            response = "Perk spawning is disabled in this round.";
            return false;
        }

        response = replace ? $"Spawned {RespawnPerkPickups()} perk pickups." :
            $"Spawned {SpawnPerkWave()} additional perk pickups.";
        return true;
    }

    internal bool TryGrantScpUpgrades(int count, out string response)
    {
        if (count < 1)
        {
            response = "Enter a positive number of upgrade choices.";
            return false;
        }
        if (!Round.IsRoundInProgress || RoundRestarting.RoundRestart.IsRoundRestarting)
        {
            response = "Granting SCP upgrade choices requires an active round.";
            return false;
        }
        if (!Active || !UpgradePathGiver.AllowLeveling)
        {
            response = "SCP perk leveling is disabled in this round.";
            return false;
        }
        var grants = Player.List.Where(player => player.IsSCP && player.IsAlive)
            .Select(player => (player.Nickname, Choices: ScpRoleUpgrades.QueueChoices(player, count)))
            .Where(grant => grant.Choices > 0).ToArray();
        if (grants.Length == 0)
        {
            response = "No living SCP has room for more upgrade choices.";
            return false;
        }
        response = "Granted SCP upgrade choices\n" + string.Join("\n", grants.Select(grant => $"{grant.Nickname} +{grant.Choices}"));
        return true;
    }

    internal static int SpawnPerkWave()
    {
        int previous = PerkSpawner.PerkPickups.Count;
        PerkSpawner.SpawnPerks();
        return PerkSpawner.PerkPickups.Count - previous;
    }

    internal static int RespawnPerkPickups()
    {
        ClearPerkPickups(action => action());
        return SpawnPerkWave();
    }

    private static void ClearPerkPickups(Action<Action> clean)
    {
        foreach (var pickup in Pickup.List.Where(p => PerkSpawner.PerkPickups.ContainsKey(p.Serial)).ToArray()) clean(pickup.Destroy);
        PerkSpawner.PerkPickups.Clear();
        foreach (var light in PerkSpawner.LightSources.Values.ToArray())
            if (light.Base != null) clean(light.Destroy);
        PerkSpawner.LightSources.Clear();
    }

    internal void Resume()
    {
        if (Active) return;
        PerkManager.RegisteredPerks.Clear();
        UpgradePathManager.RegisteredUpgrades.Clear();
        Gambler.PositiveEffects.Clear();
        Gambler.NegativeEffects.Clear();
        RecipeManager.All.Clear();
        GameModeManager.Registry.Clear();
        ScoringManager.Events.Clear();
        AccessTools.Field(typeof(UpgradePathGiver), "_scpLevel").SetValue(null, 1);
        AccessTools.Field(typeof(UpgradePathGiver), "_scpTeamExperience").SetValue(null, 0);
        Active = true;
        upstreamEnabled = true;
        spawnedOnDetonation = false;
        spawnedOnDecontamination = false;
        try
        {
            arcade.Enable();
            ScpPerkProgression.Enable();
            ScpRoleUpgrades.Enable();
            ArcadeContentPolicy.Apply();
            PlayerEvents.Death += ScpKilled;
            PlayerEvents.Death += TrailblazerItemPatch.PlayerDied;
            PlayerEvents.InspectedKeycard += TrailblazerItemPatch.KeycardInspected;
            WarheadEvents.Detonated += WarheadDetonated;
            ServerEvents.LczDecontaminationStarted += LightContainmentClosed;
            foreach (Player player in Player.List.Where(p => !p.IsHost && (!p.IsNpc || RoundParticipants.IsRegistered(p))))
                player.GetPerkInventory().BaseLimit = player.IsSCP ? 2 : 5;
        }
        catch
        {
            Suspend();
            throw;
        }
    }

    internal void Suspend()
    {
        Epoch++;
        ScpPerkProgression.Disable();
        ScpRoleUpgrades.Disable();
        PlayerEvents.Death -= ScpKilled;
        PlayerEvents.Death -= TrailblazerItemPatch.PlayerDied;
        PlayerEvents.InspectedKeycard -= TrailblazerItemPatch.KeycardInspected;
        WarheadEvents.Detonated -= WarheadDetonated;
        ServerEvents.LczDecontaminationStarted -= LightContainmentClosed;
        Active = false;
        if (Cleaning) return;
        Cleaning = true;
        var failures = new List<Exception>();
        void Clean(Action action)
        {
            try { action(); }
            catch (Exception error) { failures.Add(error); }
        }
        try
        {
            if (upstreamEnabled)
            {
                upstreamEnabled = false;
                Clean(arcade.Disable);
                var handler = (Action<ReferenceHub, ServerSpecificSettingBase>)Delegate.CreateDelegate(typeof(Action<ReferenceHub, ServerSpecificSettingBase>), AccessTools.Method(typeof(SSSManager), "OnPressKeybind"));
                ServerSpecificSettingsSync.ServerOnSettingValueReceived -= handler;
            }
            PerkSpawner.AllowSpawn = false;
            UpgradePathGiver.AllowLeveling = false;
            GameModeManager.Allow = false;
            Clean(() => GameModeManager.Current = null);
            PerkSpawner.PerkSpawnRules = PerkSpawner.DefaultSpawnRules;
            GameModeManager.ForcedRound = false;
            foreach (var inventory in PerkManager.Inventories.Values.ToArray())
                foreach (var perk in inventory.Perks.ToArray()) Clean(() => inventory.RemovePerk(perk));
            PerkManager.Inventories.Clear();
            foreach (var container in CustomEffectManager.Containers.Values.ToArray()) Clean(container.ClearEffects);
            CustomEffectManager.Containers.Clear();
            foreach (var projectile in ProjectileManager.All.ToArray()) Clean(projectile.Destroy);
            ProjectileManager.All.Clear();
            foreach (var deployable in DeployableManager.AllDeployables.ToArray()) Clean(deployable.Destroy);
            DeployableManager.AllDeployables.Clear();
            ClearPerkPickups(Clean);
            Shopkeeper.ClaimStatus.Clear();
            RecipeManager.All.Clear();
            ScoringManager.Events.Clear();
            Clean(ArcadeSubscriptions.Clear);
            var settings = ServerSpecificSettingsSync.DefinedSettings ?? Array.Empty<ServerSpecificSettingBase>();
            var filtered = settings.Where(s => !IsArcadeSetting(s)).ToArray();
            if (filtered.Length != settings.Length)
            {
                ServerSpecificSettingsSync.DefinedSettings = filtered;
                ServerSpecificSettingsSync.SendToAll();
            }
        }
        finally { Cleaning = false; }
        if (failures.Count > 0) throw new AggregateException("SwiftArcade cleanup failed.", failures);
    }

    internal static bool IsArcadeSetting(ServerSpecificSettingBase setting) => setting.SettingId >= 20070923 && setting.SettingId <= 20070927 || setting is SSGroupHeader && setting.Label == "SwiftKraft's Arcade Mode";

    public void Dispose()
    {
        if (disposed) return;
        Suspend();
        disposed = true;
    }
}

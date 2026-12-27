using System;
using System.Linq;
using CommandSystem;
using HarmonyLib;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.Scp079Events;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Console;
using LabApi.Features.Wrappers;
using LabApi.Loader.Features.Plugins;
using MEC;
using Methadrenaline.Server.Core;
using PlayerRoles;
using PlayerStatsSystem;
using UnityEngine;
using Logger = LabApi.Features.Console.Logger;

namespace Methadrenaline.Server;

public sealed class ServerPlugin : Plugin<Config>
{
    private const string PatchId = "methadrenaline.server";
    private Harmony? harmony;
    internal static ServerPlugin? Instance { get; private set; }
    internal EventDirector Director { get; private set; } = null!;
    internal LocalizationService? Localization { get; private set; }
    internal PerkRoundController? PerkRounds { get; private set; }
    internal BraceletController? Bracelets { get; private set; }
    internal ParavozController? Paravoz { get; private set; }
    internal ModeVotingController? ModeVoting { get; private set; }
    internal BlackoutRound Blackout { get; } = new();
    internal WarheadAudio WarheadPlayback { get; } = new();
    internal SiteMapController? SiteMaps { get; private set; }
    internal FortuneCoin Coin { get; } = new();
    internal HideAndSeekRound HideAndSeek { get; } = new();
    internal RoundModifiers Modifiers { get; } = new();
    internal EscortRound Escort { get; } = new();
    internal bool RestrictNavigationItems => HideAndSeek.Active || IsParavozRound || Escort.Active || PerkRounds?.Policy.Mode == Methadrenaline.Server.Core.CommunityRoundMode.Escort;
    internal bool IsParavozRound => Paravoz?.Active == true || PerkRounds?.Policy.Mode == Methadrenaline.Server.Core.CommunityRoundMode.Paravoz;
    public override string Name => "METHADRENALINE";
    public override string Author => "Wechirok";
    public override string Description => "Private community gameplay and temporary facility anomalies.";
    public override Version Version => new(1, 27, 0);
    public override LabApi.Loader.Features.Plugins.Enums.LoadPriority Priority => LabApi.Loader.Features.Plugins.Enums.LoadPriority.Lowest;
    public override Version RequiredApiVersion => new(1, 1, 7);

    public override void Enable()
    {
        Config.Validate();
        Instance = this;
        Director = new EventDirector(Config);
        try
        {
            harmony = new Harmony(PatchId);
            Localization = new LocalizationService();
            PerkRounds = new PerkRoundController();
            Bracelets = new BraceletController();
            Paravoz = new ParavozController();
            SiteMaps = new SiteMapController();
            harmony.PatchAll(typeof(ServerPlugin).Assembly);
            Localization.Enable();
            PerkRounds.Initialize();
            Bracelets.Enable();
            Paravoz.Enable();
            Escort.Enable();
            HideAndSeek.Enable();
            Modifiers.Enable();
            Vulpes.Enable();
            SiteMaps.Enable();
            Coin.Enable(Config);
            Blackout.Audio.Load(Config.BlackoutPrivateAmbienceFile, Config.BlackoutEffectsDirectory);
            WarheadPlayback.Enable(Config.WarheadAudioDirectory);
            InventorySystem.Items.Pickups.ItemPickupBase.OnPickupAdded += Blackout.PickupAdded;
            if (Config.ModeVotingEnabled)
            {
                ModeVoting = new ModeVotingController(Config, Localization);
                ModeVoting.Enable();
            }
            ServerEvents.RoundStarted += RoundStarted;
            ServerEvents.RoundEnded += RoundEnded;
            ServerEvents.WaitingForPlayers += Reset;
            ServerEvents.RoundRestarted += Reset;
            ServerEvents.WaveRespawned += WaveRespawned;
            ServerEvents.LczDecontaminationStarting += DecontaminationStarting;
            WarheadEvents.Starting += WarheadStarting;
            PlayerEvents.ChangedRole += ChangedRole;
            PlayerEvents.ChangingRole += ChangingRole;
            PlayerEvents.Joined += Joined;
            PlayerEvents.Left += Left;
            PlayerEvents.Hurting += Hurting;
            PlayerEvents.IdlingTesla += IdlingTesla;
            PlayerEvents.TriggeringTesla += TriggeringTesla;
            Scp079Events.UsingTesla += UsingTesla;
            PlayerEvents.InteractingDoor += InteractingDoor;
            PlayerEvents.UsingRadio += UsingRadio;
            PlayerEvents.ChangingRadioRange += ChangingRadioRange;
            Logger.Info($"[METHADRENALINE] Enabled: preferences={Config.PreferredScpRoles}, maximum SCPs={RolePolicy.MaxScps}, radios={Config.RadiosForHumans}, events={Config.EventsEnabled}, chaos=1-2 bundles/round, chaos notifications=off; modes=Vanilla (almost)/Paravoz/Blackout/Escort/Hide and Seek; radios=infinite; random_grenades=off.");
        }
        catch
        {
            Disable();
            throw;
        }
    }

    public override void Disable()
    {
        ServerEvents.RoundStarted -= RoundStarted;
        ServerEvents.RoundEnded -= RoundEnded;
        ServerEvents.WaitingForPlayers -= Reset;
        ServerEvents.RoundRestarted -= Reset;
        ServerEvents.WaveRespawned -= WaveRespawned;
        ServerEvents.LczDecontaminationStarting -= DecontaminationStarting;
        WarheadEvents.Starting -= WarheadStarting;
        PlayerEvents.ChangedRole -= ChangedRole;
        PlayerEvents.ChangingRole -= ChangingRole;
        PlayerEvents.Joined -= Joined;
        PlayerEvents.Left -= Left;
        PlayerEvents.Hurting -= Hurting;
        PlayerEvents.IdlingTesla -= IdlingTesla;
        PlayerEvents.TriggeringTesla -= TriggeringTesla;
        Scp079Events.UsingTesla -= UsingTesla;
        PlayerEvents.InteractingDoor -= InteractingDoor;
        PlayerEvents.UsingRadio -= UsingRadio;
        PlayerEvents.ChangingRadioRange -= ChangingRadioRange;
        InventorySystem.Items.Pickups.ItemPickupBase.OnPickupAdded -= Blackout.PickupAdded;
        WarheadPlayback.Dispose();
        Blackout.Reset();
        Blackout.Audio.Dispose();
        ModeVoting?.Dispose();
        ModeVoting = null;
        SiteMaps?.Dispose();
        SiteMaps = null;
        Coin.Dispose();
        Vulpes.Disable();
        Modifiers.Disable();
        HideAndSeek.Disable();
        Escort.Disable();
        Paravoz?.Dispose();
        Paravoz = null;
        Director?.Dispose();
        Bracelets?.Dispose();
        Bracelets = null;
        PerkRounds?.Dispose();
        PerkRounds = null;
        Localization?.Dispose();
        Localization = null;
        harmony?.UnpatchAll(PatchId);
        harmony = null;
        if (Instance == this) Instance = null;
    }

    private void RoundStarted()
    {
        var mode = PerkRounds?.Policy.Mode;
        Director.BeginRound(mode);
        Modifiers.Begin(mode);
        if (mode == Methadrenaline.Server.Core.CommunityRoundMode.Paravoz) Paravoz!.BeginRound();
        if (mode == Methadrenaline.Server.Core.CommunityRoundMode.Blackout) Blackout.Begin();
        if (mode == Methadrenaline.Server.Core.CommunityRoundMode.Escort) Paravoz!.RemoveSurfacePasses();
        if (mode == Methadrenaline.Server.Core.CommunityRoundMode.HideAndSeek) return;
        ConfigureRespawns();
        var loot = SiteMaps!.PlanSpawns(!RestrictNavigationItems);
        SiteMaps.BeginRound(loot.Maps);
        Coin.BeginRound(loot.Coins);
    }

    private void WaveRespawned(WaveRespawnedEventArgs _) => Timing.CallDelayed(0.25f, () =>
    {
        if (Instance == this && Round.IsRoundInProgress) ConfigureRespawns();
    });

    private void ConfigureRespawns()
    {
        if (EventDirector.Participants.Count() > 6) return;
        foreach (var wave in new RespawnWave?[] { RespawnWaves.PrimaryMtfWave, RespawnWaves.PrimaryChaosWave })
        {
            if (wave != null && wave.TimeLeft > Config.SmallServerRespawnLimit)
                wave.TimeLeft = Config.SmallServerRespawnLimit;
        }
    }
    private void RoundEnded(RoundEndedEventArgs _) => ResetRound(keepBlackoutAnnouncementsMuted: true);
    private void Reset() => ResetRound(keepBlackoutAnnouncementsMuted: false);

    private void ResetRound(bool keepBlackoutAnnouncementsMuted)
    {
        HideAndSeek.Reset();
        ResetOtherRoundModes(keepBlackoutAnnouncementsMuted);
    }

    private void ResetOtherRoundModes(bool keepBlackoutAnnouncementsMuted)
    {
        Vulpes.Reset();
        Modifiers.Reset();
        Escort.Reset();
        Director.Reset();
        Blackout.Reset(keepBlackoutAnnouncementsMuted);
        Paravoz?.Reset();
        SiteMaps?.Reset();
        Coin.Reset();
    }

    internal bool BeginHideAndSeekSolo(int playerId, bool asHunter, out string response)
    {
        var players = RoundParticipants.ConnectedPlayers.ToArray();
        if (!Round.IsRoundInProgress || RoundRestarting.RoundRestart.IsRoundRestarting || players.Length != 1)
        { response = "Solo Hide and Seek requires exactly one connected player and an active round."; return false; }
        if (players[0].PlayerId != playerId)
        { response = "Player not found."; return false; }
        if (HideAndSeek.Active)
        { response = "Hide and Seek is already active."; return false; }
        if (!HideAndSeek.Plan())
        { response = "Hide and Seek could not find a playable arena."; return false; }

        try
        {
            ResetOtherRoundModes(keepBlackoutAnnouncementsMuted: false);
            PerkRounds!.Reset();
            var mode = PerkRounds.Policy.BeginMode(() => Methadrenaline.Server.Core.CommunityRoundMode.HideAndSeek);
            Director.BeginRound(mode);
            foreach (var npc in RoundParticipants.All.Where(player => player.IsNpc && player.IsAlive).ToArray())
                npc.SetRole(RoleTypeId.Spectator, RoleChangeReason.RemoteAdmin, RoleSpawnFlags.None);
            HideAndSeek.BeginSolo(players[0], asHunter);
            LabApi.Features.Wrappers.Server.SendBroadcast(PerkRounds.Policy.Message, 10, Broadcast.BroadcastFlags.Normal, true);
            response = "Solo Hide and Seek started. The dummy is the " + (asHunter ? "hider." : "hunter.");
            return true;
        }
        catch (Exception error)
        {
            Logger.Error("[METHADRENALINE] Solo Hide and Seek setup failed: " + error);
            HideAndSeek.Reset();
            Round.Restart();
            response = "Solo Hide and Seek setup failed. Restarting the round.";
            return false;
        }
    }

    private void UsingRadio(PlayerUsingRadioEventArgs ev) { ev.Drain = 0; }
    private void ChangingRadioRange(PlayerChangingRadioRangeEventArgs ev) { ev.IsAllowed = false; }
    private void DecontaminationStarting(LczDecontaminationStartingEventArgs _) => Director.Stop();
    private void WarheadStarting(LabApi.Events.Arguments.WarheadEvents.WarheadStartingEventArgs ev)
    {
        if (HideAndSeek.Active || ev.IsAutomatic && IsParavozRound)
        {
            ev.IsAllowed = false;
            return;
        }
        Director.Stop();
    }
    private void ChangingRole(PlayerChangingRoleEventArgs ev) => Director.ForgetPlayer(ev.Player);
    private void Joined(PlayerJoinedEventArgs ev) => Blackout.Soundtrack.Apply(ev.Player);
    private void Left(PlayerLeftEventArgs ev)
    {
        Director.ForgetPlayer(ev.Player);
        Blackout.Soundtrack.Forget(ev.Player);
    }
    private void InteractingDoor(PlayerInteractingDoorEventArgs ev) => Director.DoorTouched(ev.Door);

    private static void IdlingTesla(PlayerIdlingTeslaEventArgs ev)
    {
        if (BlackoutWarnings.Muted) ev.IsAllowed = false;
    }

    private static void TriggeringTesla(PlayerTriggeringTeslaEventArgs ev)
    {
        if (BlackoutWarnings.Muted) ev.IsAllowed = false;
    }

    private static void UsingTesla(Scp079UsingTeslaEventArgs ev)
    {
        if (BlackoutWarnings.Muted) ev.IsAllowed = false;
    }

    private void Hurting(PlayerHurtingEventArgs ev)
    {
        if (BlackoutWarnings.Muted && ev.DamageHandler is UniversalDamageHandler shock && shock.TranslationId == DeathTranslations.Tesla.Id)
        {
            ev.IsAllowed = false;
            return;
        }
        Paravoz?.Hurt(ev);
        if (ev.DamageHandler is UniversalDamageHandler damage && damage.TranslationId == DeathTranslations.Falldown.Id && Director.ProtectFromFall(ev.Player))
            ev.IsAllowed = false;
    }

    private void ChangedRole(PlayerChangedRoleEventArgs ev)
    {
        Player player = ev.Player;
        int life = player.LifeId;
        if (!player.IsNpc && !player.IsDummy && !player.IsHost)
            Timing.CallDelayed(0.2f, () =>
            {
                if (Instance != this || player.IsDestroyed || player.LifeId != life) return;
                UltimateHUD.Hints.RefreshAll(player);
                foreach (var target in RoundParticipants.ConnectedPlayers.Where(p => p.IsAlive)) UltimateHUD.Hints.RefreshSpectatorList(target);
            });
        Timing.CallDelayed(0.25f, () =>
        {
            if (Instance != this || !player.GameObject || !player.IsHuman || player.IsTutorial || player.LifeId != life || player.IsHost) return;
            if (HideAndSeek.Active) return;
            if (Escort.Active && Escort.IsPrisoner(BraceletController.Life(player))) return;
            if ((player.IsNpc || player.IsDummy) && !RoundParticipants.IsRegistered(player) && !Blackout.Active) return;
            if (Paravoz?.IsParavoz(player) == true) return;
            try
            {
                if (Blackout.Active) Blackout.Equip(player);
                else if (Config.RadiosForHumans && !player.Items.Any(item => item.Type == ItemType.Radio))
                {
                    if (player.AddItem(ItemType.Radio) == null)
                        Pickup.Create(ItemType.Radio, player.Position + Vector3.up * 0.3f);
                }
                if ((player.IsNpc || player.IsDummy) && !RoundParticipants.IsRegistered(player)) return;
                if (Config.ClassDStartingCard && player.Role == RoleTypeId.ClassD && !player.Items.Any(item => item.Type.ToString().StartsWith("Keycard", StringComparison.Ordinal)))
                    player.AddItem(ItemType.KeycardScientist);
            }
            catch (Exception error) { Logger.Error($"[METHADRENALINE] Starter equipment failed: {error}"); }
        });
    }
}

[CommandHandler(typeof(GameConsoleCommandHandler))]
[CommandHandler(typeof(RemoteAdminCommandHandler))]
public sealed class CommunityCommand : ICommand
{
    public string Command => "md";
    public string[] Aliases => Array.Empty<string>();
    public string Description => "Manage METHADRENALINE. Use md help to list commands.";

    private const string Help = """
        METHADRENALINE commands (FacilityManagement)

        Status and items
          md [status]                     Show event, round and plugin status.
          md map <player ID>              Equip a Site-02 Map.
          md coin <player ID>             Equip a Fortune Coin.
          md grenade                      Spawn a grenade during an active round.

        Events
          md event <name>                 Start chaos, gravity, levitation, blackout, doors or signals.
          md stop                         Stop active events.
          md pause | md resume             Pause or resume automatic events.

        Modes and perks
          md mode                         Show Paravoz and the next mode override.
          md mode next <mode>             Override the next round (Plain, Perks, Paravoz, Blackout, Escort or HideAndSeek).
          md mode solo carrier|runner <player ID>   Start a Paravoz solo test.
          md mode solo hunter|hider <player ID>     Start a Hide and Seek solo test.
          md mode cancel                  Cancel the active solo test.
          md perks [status]               Show the current perk status.
          md perks respawn                Replace perk pickups on the map in an active perks round.
          md perks spawn                  Spawn an additional wave of perk pickups.
          md perks upgrades <count>       Give each living SCP up to that many perk upgrade choices.

        Bracelets
          md bracelets                    Show bracelet status.
          md bracelets test <player ID>    Start the prisoner playtest.
          md bracelets captor-test <player ID>   Start the captor playtest.
          md bracelets cancel             Cancel the bracelet playtest.

        Diagnostics
          md 7019 self                    Become SCP-7019 in Vanilla or Blackout.
          md 7019 test                    Place a test captain in front of the only player.
          md 7019 stop                    Remove the solo test captain.
          md 7019-npc test                Spawn an AI-controlled SCP-7019 in a solo round.
          md 7019-npc stop                Remove the test NPC.
          md diagnose                     Check the facility event director.
          md gameplay                     Run gameplay checks.
          md environmentcheck             Run Paravoz environment checks.
          md mapcheck                     Run Site-02 Map checks.
          md localization                 Check localization.
          md voting                       Check mode voting.
          md perks diagnose               Check perks on an empty server in the lobby.
          md bracelets diagnose           Check bracelets on an empty server in the lobby.
        """;

    public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        if (!sender.CheckPermission(PlayerPermissions.FacilityManagement)) { response = "FacilityManagement permission required."; return false; }
        var plugin = ServerPlugin.Instance;
        if (plugin == null) { response = "METHADRENALINE is disabled."; return false; }
        string action = arguments.Count == 0 ? "status" : arguments.Array![arguments.Offset].ToLowerInvariant();
        switch (action)
        {
            case "help": response = Help; return true;
            case "7019":
            case "7019-npc": return VulpesPractice.Run(arguments, sender, action == "7019-npc", out response);
            case "environmentcheck": response = ParavozEnvironmentDiagnostics.Run(plugin); return response == "Environment diagnostics started.";
            case "mapcheck": response = SiteMapOnlyDiagnostics.Run(plugin); return response == "Site map diagnostics started.";
            case "map":
                if (arguments.Count != 2 || !int.TryParse(arguments.Array![arguments.Offset + 1], out int mapPlayerId))
                { response = "Usage: md map <player ID>"; return false; }
                var mapPlayer = Player.Get(mapPlayerId);
                if (mapPlayer == null || mapPlayer.IsHost || mapPlayer.IsNpc || mapPlayer.IsDummy)
                { response = "Player not found."; return false; }
                response = plugin.SiteMaps?.GiveTo(mapPlayer) ?? "Site-02 Map is disabled.";
                return response == "Site-02 Map equipped.";
            case "coin":
                if (arguments.Count != 2 || !int.TryParse(arguments.Array![arguments.Offset + 1], out int coinPlayerId))
                { response = "Usage: md coin <player ID>"; return false; }
                var coinPlayer = Player.Get(coinPlayerId);
                if (coinPlayer == null || coinPlayer.IsHost || coinPlayer.IsNpc || coinPlayer.IsDummy)
                { response = "Player not found."; return false; }
                response = plugin.Coin.GiveTo(coinPlayer);
                return response == FortuneCoin.Equipped;
            case "status":
                bool patched = Harmony.GetPatchInfo(AccessTools.Method(typeof(PlayerRoles.RoleAssign.ScpSpawner), nameof(PlayerRoles.RoleAssign.ScpSpawner.SpawnScps)))?.Prefixes.Any(p => p.owner == "methadrenaline.server") == true;
                response = $"{plugin.Director.Status}; role_patch={patched}; mtf_wait={RespawnWaves.PrimaryMtfWave?.TimeLeft:0}; chaos_wait={RespawnWaves.PrimaryChaosWave?.TimeLeft:0}; {plugin.PerkRounds?.Status}; {plugin.Bracelets?.Status}; {plugin.Paravoz?.Status}";
                return patched;
            case "stop": plugin.Director.Stop(); response = plugin.Director.Status; return true;
            case "pause": plugin.Director.Pause(true); response = plugin.Director.Status; return true;
            case "resume": plugin.Director.Pause(false); response = plugin.Director.Status; return true;
            case "diagnose": response = plugin.Director.Diagnostics(); return !response.Contains("FAIL");
            case "gameplay": response = GameplayDiagnostics.Run(plugin); return response == "Gameplay diagnostics started.";
            case "voting": response = VotingDiagnostics.Run(plugin); return !response.Contains("FAIL") && !response.Contains("require");
            case "localization": response = plugin.Localization == null ? "Localization is disabled." : plugin.Localization.Diagnostics() + "\n" + LocalizationDiagnostics.Run(plugin.Localization); return !response.Contains("FAIL");
            case "perks":
                if (arguments.Count == 1) { response = plugin.PerkRounds!.Status; return true; }
                if (arguments.Count == 3 && arguments.Array![arguments.Offset + 1].Equals("upgrades", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(arguments.Array[arguments.Offset + 2], out int upgrades))
                    return plugin.PerkRounds!.TryGrantScpUpgrades(upgrades, out response);
                if (arguments.Count == 2)
                {
                    switch (arguments.Array![arguments.Offset + 1].ToLowerInvariant())
                    {
                        case "status": response = plugin.PerkRounds!.Status; return true;
                        case "respawn": return plugin.PerkRounds!.TrySpawnPerks(replace: true, out response);
                        case "spawn": return plugin.PerkRounds!.TrySpawnPerks(replace: false, out response);
                        case "diagnose": response = PerkRoundDiagnostics.Run(plugin.PerkRounds!); return !response.Contains("FAIL") && !response.Contains("require");
                    }
                }
                response = "Use md perks status, md perks respawn, md perks spawn, md perks upgrades <count> or md perks diagnose.";
                return false;
            case "bracelets":
                if (arguments.Count == 3 && arguments.Array![arguments.Offset + 1] == "captor-test" && int.TryParse(arguments.Array![arguments.Offset + 2], out int captorId))
                { response = plugin.Bracelets!.Playtest!.StartCaptor(captorId); return response == "Captor bracelet playtest preparing."; }
                if (arguments.Count == 3 && arguments.Array![arguments.Offset + 1] == "test" && int.TryParse(arguments.Array![arguments.Offset + 2], out int targetId))
                { response = plugin.Bracelets!.Playtest!.Start(targetId); return response == "Bracelet playtest preparing."; }
                if (arguments.Count == 2 && arguments.Array![arguments.Offset + 1] == "cancel")
                { plugin.Bracelets!.Playtest!.Dispose(); response = plugin.Bracelets.Status; return true; }
                response = arguments.Count == 2 && arguments.Array![arguments.Offset + 1] == "diagnose" ? BraceletDiagnostics.Run(plugin.Bracelets!) : plugin.Bracelets!.Status;
                return !response.Contains("FAIL");
            case "mode":
                if (arguments.Count >= 2 && arguments.Array![arguments.Offset + 1].Equals("solo", StringComparison.OrdinalIgnoreCase))
                {
                    if (arguments.Count == 4 && int.TryParse(arguments.Array[arguments.Offset + 3], out int soloId))
                    {
                        string role = arguments.Array[arguments.Offset + 2].ToLowerInvariant();
                        if (role is "hunter" or "hider") return plugin.BeginHideAndSeekSolo(soloId, role == "hunter", out response);
                        if (role is "carrier" or "runner")
                        {
                            if (plugin.HideAndSeek.Active) { response = "Hide and Seek is already active."; return false; }
                            response = plugin.Paravoz!.BeginSolo(soloId, role == "carrier");
                            return response == "Solo Paravoz test started.";
                        }
                    }
                    response = "Usage: md mode solo carrier|runner|hunter|hider <player ID>";
                    return false;
                }
                if (arguments.Count == 2 && arguments.Array![arguments.Offset + 1].Equals("cancel", StringComparison.OrdinalIgnoreCase))
                {
                    if (plugin.HideAndSeek.SoloActive)
                    {
                        plugin.HideAndSeek.Reset();
                        Round.Restart();
                        response = "Solo Hide and Seek test stopped. Restarting the round.";
                        return true;
                    }
                    if (!plugin.Paravoz!.SoloActive) { response = "No solo test is active."; return false; }
                    plugin.Paravoz.Reset(); response = "Solo Paravoz test stopped."; return true;
                }
                if (arguments.Count == 3 && arguments.Array![arguments.Offset + 1].Equals("next", StringComparison.OrdinalIgnoreCase) &&
                    Enum.TryParse<Methadrenaline.Server.Core.CommunityRoundMode>(arguments.Array[arguments.Offset + 2], true, out var nextMode) && Enum.IsDefined(typeof(Methadrenaline.Server.Core.CommunityRoundMode), nextMode))
                {
                    int players = EventDirector.Participants.Count();
                    if (RoundParticipants.NpcsOnly && nextMode != CommunityRoundMode.Perks)
                    { response = "NPC-only rounds use Vanilla (almost) + perks."; return false; }
                    if (nextMode == Methadrenaline.Server.Core.CommunityRoundMode.Escort && players < Methadrenaline.Server.Core.ModeVotePolicy.EscortMinimum)
                    { response = "Escort requires at least three players."; return false; }
                    if (nextMode == Methadrenaline.Server.Core.CommunityRoundMode.HideAndSeek && players < Methadrenaline.Server.Core.ModeVotePolicy.MinimumPlayers)
                    { response = "Hide and Seek requires at least two players."; return false; }
                    plugin.PerkRounds!.NextMode = nextMode;
                    response = "Next round mode: " + nextMode;
                    return true;
                }
                response = plugin.Paravoz!.Status + "; next=" + (plugin.PerkRounds!.NextMode?.ToString() ?? "random"); return true;
            case "grenade":
                if (!Round.IsRoundInProgress) { response = "An active round is required."; return false; }
                response = plugin.Director.SpawnRandomGrenade() ? "Grenade spawned." : "No eligible player."; return response == "Grenade spawned.";
            case "event":
                if (arguments.Count != 2) { response = "Usage: md event chaos|gravity|levitation|blackout|doors|signals"; return false; }
                return plugin.Director.TryStart(arguments.Array![arguments.Offset + 1].ToLowerInvariant(), false, out response);
            default: response = Description; return false;
        }
    }
}

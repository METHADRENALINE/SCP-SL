using System.Collections.Generic;
using System.Linq;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using LabApi.Features;
using LabApi.Features.Wrappers;
using MEC;
using Methadrenaline.Server.Core;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Methadrenaline.Server;

internal sealed class RoundModifiers
{
    private sealed class Infection(Player player, double onset)
    {
        internal readonly int Life = player.LifeId;
        internal readonly VirusClock Clock = new(onset);
        internal Vector3 PreviousScale;
    }

    private readonly Dictionary<Player, Infection> infections = new();
    private readonly List<Player> due = new();
    private readonly RoundModifierAudio audio = new();
    private Player? agent;
    private int agentLife;
    private AgentClock? clock;
    private bool sequenceStarted;
    private float nextCheck;
    private int epoch;
    private bool refreshLabels;

    internal RoundModifiers() => Voice = new VoicePacketProcessor("Shelley virus", Symptomatic, () =>
    {
        var pitch = new HiderVoicePitch(RoundModifierPolicy.VoiceRatio);
        return (pitch.Process, pitch.Reset);
    });

    internal VoicePacketProcessor Voice { get; }
    internal Player? Agent => agent is { IsDestroyed: false, IsAlive: true } && agent.LifeId == agentLife ? agent : null;
    internal bool IsAgent(Player? player) => player != null && player == Agent;
    internal string Countdown => clock?.Hud(Time.unscaledTime) ?? "";
    internal int? TimeLeft(Player player) => IsAgent(player) ? clock?.Remaining(Time.unscaledTime) : null;
    internal bool Infected(Player player) => infections.TryGetValue(player, out var infection) && infection.Life == player.LifeId;
    internal bool Symptomatic(Player player) => infections.TryGetValue(player, out var infection) &&
        infection.Life == player.LifeId && infection.Clock.Active;

    internal void Enable()
    {
        audio.Load();
        PlayerEvents.Death += Death;
        PlayerRoleManager.OnServerRoleSet += LeavingRole;
        PlayerEvents.Left += Left;
        PlayerEvents.Escaping += Escaping;
        ServerEvents.RoundEndingConditionsCheck += CheckEnding;
        ServerEvents.RoundEnding += RoundEnding;
        StaticUnityMethods.OnFixedUpdate += Tick;
    }

    internal void Begin(CommunityRoundMode? mode)
    {
        if (!RoundModifierPolicy.Enabled(mode)) return;
        int round = ++epoch;
        var participants = RoundParticipants.All.ToArray();
        bool assign = RoundModifierPolicy.AssignAgent(participants.Length, Random.Range(0, 100));
        bool infect = RoundModifierPolicy.Infect(Random.Range(0, 100));
        if (!assign && !infect) return;
        Timing.CallDelayed(.35f, () =>
        {
            if (round != epoch || !Round.IsRoundInProgress) return;
            var living = participants.Where(p => !p.IsDestroyed && p.IsAlive && !p.IsTutorial && p.RoleBase is IFpcRole).ToArray();
            if (assign)
            {
                var humans = living.Where(p => p.IsHuman).ToArray();
                if (humans.Length != 0) Assign(humans[Random.Range(0, humans.Length)]);
            }
            if (infect && living.Length != 0) Expose(living[Random.Range(0, living.Length)], Time.unscaledTime);
        });
    }

    private void Assign(Player player)
    {
        agent = player;
        agentLife = player.LifeId;
        clock = new AgentClock(Time.unscaledTime);
        sequenceStarted = false;
        refreshLabels = true;
        if (!RoundParticipants.IsHumanClient(player)) return;
        ServerPlugin.Instance!.Bracelets!.UpdateHud();
        audio.Play(player, personal: true);
    }

    private void Death(PlayerDeathEventArgs ev)
    {
        if (ev.Attacker != ev.Player && IsAgent(ev.Attacker) && ev.OldRole.GetTeam() != Team.Dead)
            clock?.RegisterKill(Time.unscaledTime);
    }

    private void Escaping(PlayerEscapingEventArgs ev)
    {
        if (IsAgent(ev.Player)) ev.IsAllowed = false;
    }

    private static bool Alone(Player survivor) =>
        !RoundParticipants.All.Any(p => p != survivor && p.IsAlive && !p.IsTutorial);

    private void CheckEnding(RoundEndingConditionsCheckEventArgs ev)
    {
        if (Agent is { } survivor) ev.CanEnd = !Round.IsLocked && Alone(survivor);
    }

    private void RoundEnding(RoundEndingEventArgs ev)
    {
        if (Agent is not { } survivor) return;
        if (!Alone(survivor)) ev.IsAllowed = false;
        else ev.LeadingTeam = RoundSummary.LeadingTeam.FacilityForces;
    }

    private void Expose(Player player, float onset)
    {
        if (!infections.ContainsKey(player)) infections.Add(player, new Infection(player, onset));
    }

    private void Sneeze(Player source, float now)
    {
        var room = source.Room?.Base;
        if (room != null)
        {
            foreach (var player in RoundParticipants.All)
            {
                if (!player.IsAlive || player.IsTutorial || infections.ContainsKey(player) || player.Room?.Base != room) continue;
                Expose(player, now + Random.Range(0f, VirusClock.IncubationSeconds));
            }
        }
        RoundParticipants.ReportSneeze(source, RoundModifierPolicy.Radius);
        if (RoundParticipants.ConnectedPlayers.Any()) audio.Play(source, personal: false);
    }

    private void Tick()
    {
        if (agent == null && infections.Count == 0 && !refreshLabels) return;
        float now = Time.unscaledTime;
        if (now < nextCheck) return;
        nextCheck = now + .1f;
        if (agent != null)
        {
            if (Agent == null) Remove(agent);
            else if (!sequenceStarted && clock!.Expired(now))
                sequenceStarted = ServerPlugin.Instance!.Bracelets!.StartAgentSequence(agent);
        }

        due.Clear();
        foreach (var pair in infections)
        {
            var player = pair.Key;
            var infection = pair.Value;
            if (player.IsDestroyed || !player.IsAlive || player.LifeId != infection.Life)
            {
                due.Add(player);
                continue;
            }
            if (infection.Clock.Activate(now))
            {
                infection.PreviousScale = player.Scale;
                player.Scale = Vector3.one * RoundModifierPolicy.Scale;
                refreshLabels = true;
            }
            if (infection.Clock.Sneeze(now)) due.Add(player);
        }
        foreach (var player in due)
        {
            if (player.IsDestroyed || !player.IsAlive || !Symptomatic(player)) Remove(player);
            else Sneeze(player, now);
        }
        if (!refreshLabels) return;
        refreshLabels = false;
        foreach (var viewer in RoundParticipants.ConnectedPlayers) RoleHudLocalization.Refresh(viewer.ReferenceHub);
    }

    private void LeavingRole(ReferenceHub hub, RoleTypeId next, RoleChangeReason reason)
    {
        if ((agent != null || infections.Count != 0) && Player.Get(hub) is { } player) Remove(player);
    }
    private void Left(PlayerLeftEventArgs ev) => Remove(ev.Player);

    private void Remove(Player player)
    {
        if (agent == player)
        {
            agent = null;
            clock = null;
            ServerPlugin.Instance?.Bracelets?.UpdateHud();
            refreshLabels = true;
        }
        if (!infections.TryGetValue(player, out var infection)) return;
        infections.Remove(player);
        if (!infection.Clock.Active) return;
        if (!player.IsDestroyed)
        {
            Voice.Forget(player.NetworkId);
            if (player.Scale == Vector3.one * RoundModifierPolicy.Scale) player.Scale = infection.PreviousScale;
        }
        refreshLabels = true;
    }

    internal void Reset()
    {
        ++epoch;
        if (agent != null) Remove(agent);
        foreach (var player in infections.Keys.ToArray()) Remove(player);
        due.Clear();
        nextCheck = 0;
        Voice.Reset();
        audio.Stop();
    }

    internal void Disable()
    {
        StaticUnityMethods.OnFixedUpdate -= Tick;
        PlayerEvents.Death -= Death;
        PlayerRoleManager.OnServerRoleSet -= LeavingRole;
        PlayerEvents.Left -= Left;
        PlayerEvents.Escaping -= Escaping;
        ServerEvents.RoundEndingConditionsCheck -= CheckEnding;
        ServerEvents.RoundEnding -= RoundEnding;
        Reset();
        audio.Unload();
    }
}

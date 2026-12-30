using CustomPlayerEffects;
using LabApi.Features.Wrappers;
using MapGeneration;
using InventorySystem.Items.Radio;
using VoiceChat;
using Radio = LabApi.Features.Wrappers.RadioItem;
using Methadrenaline.Server;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private float scanUntil, nextMarker, waveUntil, watchUntil;
    private float closeSince, bestGap, disengageUntil, nextWindowCheck;
    private Player? blockedTarget;
    private FacilityMap.Passage? relief;
    private Vector3 disengagePoint, watchPoint;
    private bool knowsCountdown, knowsDecontamination;
    private float nextDisplay, nextRadio, nextVoice, listeningUntil;
    private bool UsesRadio => Player.IsHuman && !RoundParticipants.BlackoutActive &&
        (Soldier || profile.Curiosity + profile.Intelligence > 1.15f);

    private bool WarheadWarning => AlphaWarheadController.InProgress &&
        (!RoundParticipants.BlackoutActive || knowsCountdown);
    private bool DecontaminationWarning => Service.LightZoneClosing &&
        (!RoundParticipants.BlackoutActive || knowsDecontamination);

    private void ResetAwareness()
    {
        scanUntil = nextMarker = waveUntil = watchUntil = 0;
        closeSince = bestGap = disengageUntil = nextWindowCheck = nextDisplay = 0;
        blockedTarget = null;
        relief = null;
        nextRadio = nextVoice = listeningUntil = 0;
        knowsCountdown = knowsDecontamination = false;
    }

    private static Radio? Receiver(Player user)
    {
        foreach (var item in user.Items)
            if (item is Radio radio && radio.BatteryPercent > 0) return radio;
        return null;
    }

    private void TuneRadio(float now)
    {
        if (now < nextRadio || !UsesRadio || Player.IsDisarmed || visibleEnemy != null || now < threatenUntil) return;
        nextRadio = now + profile.Range(8f, 16f);
        if (Receiver(Player) is not { } radio) return;
        if (!radio.IsUsable) radio.Base.ServerProcessCmd(RadioMessages.RadioCommand.Enable);
        if (!radio.IsUsable) return;
        int range = radio.BatteryPercent < 18 ? 0 : profile.Curiosity > .68f && radio.BatteryPercent > 55 ? 2 : 1;
        if ((int)radio.RangeLevel != range && radio.Base.Ranges.Length > range)
        {
            radio.Base.ServerProcessCmd(RadioMessages.RadioCommand.ChangeRange);
            nextRadio = now + .8f;
        }
    }

    internal void HeardVoice(ReferenceHub speaker, VoiceChatChannel channel, float now)
    {
        if (now < nextVoice || visibleEnemy != null || !Player.IsAlive || speaker == Player.ReferenceHub) return;
        nextVoice = now + .45f;
        if (LabApi.Features.Wrappers.Player.Get(speaker) is not { IsAlive: true } source) return;
        if (channel == VoiceChatChannel.Proximity)
        {
            if ((source.Position - Player.Position).sqrMagnitude <= 100f) Hear(source, source.Position, cue: "voice");
            return;
        }
        if (!UsesRadio || Receiver(Player) is not { IsUsable: true } receiver ||
            Receiver(source) is not { IsUsable: true } transmitter) return;
        int range = Mathf.Max((int)receiver.RangeLevel, (int)transmitter.RangeLevel);
        if (range < 0 || range >= receiver.Base.Ranges.Length ||
            !receiver.Base.Ranges[range].CheckRange(Player.Position, source.Position, out _)) return;
        listeningUntil = now + profile.Range(1.4f, 3.2f);
        Journal?.Emit("npc.sound", new { cue = "radio", range, duration = listeningUntil - now });
        NextDecision = Mathf.Min(NextDecision, now + profile.Reaction);
    }

    private void ReadDisplays(float now)
    {
        if (!RoundParticipants.BlackoutActive || area == null || now < nextDisplay) return;
        nextDisplay = now + profile.Range(.35f, .65f);
        if (!AlphaWarheadController.InProgress) knowsCountdown = false;
        else if (!knowsCountdown)
        {
            foreach (var panel in area.WarheadDisplays)
            {
                if (!panel) continue;
                var point = panel.position;
                if (!CanInspect(point + (Player.Camera.position - point).normalized * .22f, 14f)) continue;
                knowsCountdown = true;
                break;
            }
        }
        if (!knowsDecontamination && Service.LightZoneClosing && area.Room.Zone == FacilityZone.LightContainment)
        {
            if (LightContainmentZoneDecontamination.DecontaminationController.Singleton is { IsDecontaminating: true })
                knowsDecontamination = true;
            else foreach (var panel in area.LightDisplays)
            {
                if (!panel || !CanInspect(panel.position + (Player.Camera.position - panel.position).normalized * .22f, 15f)) continue;
                knowsDecontamination = true;
                break;
            }
        }
    }

    private void LookAround(float now)
    {
        float angle = profile.Bias < 0 ? -62f : 62f;
        Vector3 direction = Quaternion.Euler(0, angle, 0) * Flat(Player.Camera.forward).normalized;
        Set(Intent.Search, null, aim: Player.Camera.position + direction * .3f);
        NextDecision = Mathf.Min(NextDecision, now + .16f);
    }

    private void CheckGoggles(float now)
    {
        if (now < nextMarker || Player.GetEffect<Scp1344>()?.IsEnabled != true || SightRange() <= 0f) return;
        nextMarker = now + 1f / 3f;
        var eye = Player.Camera;
        float limit = float.PositiveInfinity;
        Vector3 point = default;
        foreach (var target in Service.Scene)
        {
            if (target == Player || !target.IsAlive || target.RoleBase is not FpcStandardRoleBase ||
                Submerged(target) || !MayAttack(target)) continue;
            var delta = target.Position - eye.position;
            float square = delta.sqrMagnitude;
            float radius = target.Room?.Zone == FacilityZone.Surface ? 44f : 22f;
            if (square >= limit || square > radius * radius || Vector3.Dot(delta.normalized, eye.forward) < .41f) continue;
            point = target.Position;
            limit = square;
        }
        if (float.IsPositiveInfinity(limit)) return;
        memory = point;
        forgetAt = now + 1.1f;
    }

    internal void HeardReinforcements(float now)
    {
        if (Player.Team is not (Team.SCPs or Team.ChaosInsurgency or Team.ClassD) ||
            random.NextDouble() > .2f + .27f * profile.Intelligence + .23f * profile.Curiosity) return;
        waveUntil = now + profile.Range(19f, 40f);
        watchUntil = 0;
    }

    private bool CheckReinforcementGate(float now)
    {
        if (waveUntil <= now || area?.Room.Name is not (RoomName.EzGateA or RoomName.EzGateB) ||
            visibleEnemy != null || now < forgetAt || now < threatenUntil || evacuating || ridingLift) return false;
        if (watchUntil == 0)
        {
            foreach (var exit in area.Exits)
            {
                if (exit.Lift == null) continue;
                var point = exit.Across(-.5f) + Vector3.up * 1.35f;
                if (!CanInspect(point, 19f)) continue;
                watchPoint = point;
                watchUntil = now + profile.Range(1.7f, 3.9f) + 1.6f * profile.SelfPreservation;
                break;
            }
            if (watchUntil == 0) return false;
        }
        if (now >= watchUntil || !CanInspect(watchPoint, 21f))
        {
            waveUntil = 0;
            return false;
        }
        Set(Intent.Ambush, null, quiet: true, aim: watchPoint);
        return true;
    }

    private bool Investigate(float now, bool run)
    {
        if (now >= forgetAt || area == null) return false;
        Vector3 offset = memory - Player.Position;
        if (offset.sqrMagnitude < 2f || RecentlyFailed(memory, now))
        {
            forgetAt = 0;
            return false;
        }
        if (CanInspect(memory + Vector3.up * .32f, SightRange()) || Service.Map.At(memory) == area)
        {
            Set(Intent.Search, memory, run, !run);
            return true;
        }
        var end = Service.Map.At(memory);
        if (end != null && KnowsRoom(end) && Service.Map.Route(area, end, RememberedCost) is { } route)
            return FollowPassage(route, now, Intent.Search, run);
        FacilityMap.Passage? selected = null;
        float best = .17f;
        Vector3 direction = Flat(offset).normalized;
        foreach (var edge in area.Exits)
        {
            if (edge.Lift != null || !KnowsEntrance(edge)) continue;
            float alignment = Vector3.Dot(direction, Flat(edge.Entrance - Player.Position).normalized);
            if (alignment <= best || float.IsPositiveInfinity(Passable(edge))) continue;
            best = alignment;
            selected = edge;
        }
        if (selected != null) return FollowPassage(selected, now, Intent.Search, run);
        var glance = Player.Camera.position + direction * .5f;
        Set(Intent.Search, null, quiet: true, aim: glance);
        forgetAt = Mathf.Min(forgetAt, now + .75f);
        return true;
    }

    private bool BreakStalemate(Player enemy, float now)
    {
        float gap = Vector3.Distance(Player.Position, enemy.Position);
        if (enemy != blockedTarget || gap < bestGap - .65f || gap < 2.2f)
        {
            blockedTarget = enemy;
            closeSince = now;
            bestGap = gap;
            disengageUntil = 0;
            relief = null;
            return false;
        }
        if (now < disengageUntil)
        {
            if (relief != null)
                return relief.From == area && !float.IsPositiveInfinity(Passable(relief)) &&
                    FollowPassage(relief, now, Intent.Retreat, true);
            Set(Intent.Retreat, disengagePoint, true);
            return true;
        }
        if (now < nextWindowCheck || now - closeSince < 1.25f + profile.Boldness * 1.25f ||
            now >= threatenUntil && now - closeSince < 4f) return false;
        nextWindowCheck = now + 1.3f;
        if (CanWalkDirect(Player.Position, enemy.Position, false, null)) return false;
        if (TryCover(enemy, out disengagePoint) && CanWalkDirect(Player.Position, disengagePoint, false, null))
        {
            relief = null;
            disengageUntil = now + profile.Range(1.4f, 2.65f);
            Set(Intent.Retreat, disengagePoint, true);
            return true;
        }
        foreach (var exit in area!.Exits)
        {
            if (!KnowsEntrance(exit) || exit.Lift != null || float.IsPositiveInfinity(Passable(exit)) ||
                (exit.Entrance - enemy.Position).sqrMagnitude < 4f) continue;
            closeSince = now;
            relief = exit;
            disengageUntil = now + profile.Range(2.4f, 4.2f);
            return FollowPassage(exit, now, Intent.Retreat, true);
        }
        return false;
    }
}

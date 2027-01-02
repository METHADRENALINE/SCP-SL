using CustomPlayerEffects;
using HarmonyLib;
using InventorySystem.Items.Usables.Scp1344;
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
    private float scanUntil, nextGlance, nextMarker, waveUntil, watchUntil;
    private static readonly AccessTools.FieldRef<Scp1344, Scp1344XrayProviderBase[]> VisorProviders =
        AccessTools.FieldRefAccess<Scp1344, Scp1344XrayProviderBase[]>("_xrayProviders");
    private Vector3 glanceDirection, glanceOrigin, glanceAnchor;
    private Vector3? glanceStep;
    private int glanceCount;
    private float closeSince, bestGap, disengageUntil, nextWindowCheck;
    private Player? blockedTarget;
    private FacilityMap.Passage? relief;
    private Vector3 disengagePoint, watchPoint, lastAdvance;
    private Vector3 preyDirection, preyCue;
    private float lastPreyCue, quarryWeight, chaseDuration;
    private bool searchedAhead;
    private float activityUntil, cryMemoryUntil;
    private double lastDogSighting = double.NegativeInfinity;
    internal bool DogTerminated { get; private set; }
    private bool knowsCountdown, knowsDecontamination;
    private float nextDisplay, nextRadio, nextVoice, listeningUntil;
    private bool UsesRadio => Player.IsHuman && !RoundParticipants.BlackoutActive &&
        (Soldier || profile.Curiosity + profile.Intelligence > 1.15f);

    private bool WarheadWarning => AlphaWarheadController.InProgress &&
        (!RoundParticipants.BlackoutActive || knowsCountdown);
    private bool DecontaminationWarning => TransitRules.LeaveLight(Service.LightZoneRemaining,
        !RoundParticipants.BlackoutActive || knowsDecontamination, profile.SelfPreservation, profile.Intelligence);

    private void ResetAwareness()
    {
        scanUntil = nextGlance = nextMarker = waveUntil = watchUntil = 0;
        closeSince = bestGap = disengageUntil = nextWindowCheck = nextDisplay = 0;
        windowRouteUntil = windowDeadline = nextWindowRoute = 0;
        blockedTarget = null;
        quarryWeight = 0;
        relief = null;
        nextRadio = nextVoice = listeningUntil = 0;
        activityUntil = cryMemoryUntil = 0;
        knowsCountdown = knowsDecontamination = false;
    }

    internal void ResetDogKnowledge()
    {
        lastDogSighting = double.NegativeInfinity;
        DogTerminated = false;
    }

    private void SawLiveDog()
    {
        lastDogSighting = Mirror.NetworkTime.time;
        DogTerminated = false;
    }

    private void ConfirmDogDeath()
    {
        DogTerminated = true;
        if (!Player.IsAlive || !Player.IsHuman) return;
        StopAvoidingDog();
        NextDecision = Time.realtimeSinceStartup;
    }

    internal void HeardTermination(RoleTypeId role)
    {
        Cries.HeardTermination(role == RoleTypeId.Scp096);
        if (role == RoleTypeId.Scp096) StopAvoidingShy();
        else if (role == RoleTypeId.Scp939) ConfirmDogDeath();
    }

    internal void SawScpDeath(RoleTypeId role, Vector3 point, bool body)
    {
        if (role == RoleTypeId.Scp096)
        {
            Cries.ConfirmDeath();
            StopAvoidingShy();
        }
        else if (role == RoleTypeId.Scp939) ConfirmDogDeath();
        else return;
        Journal?.Emit(role == RoleTypeId.Scp096 ? "npc.096_death" : "npc.939_death",
            new { evidence = body ? "body" : "death" }, point);
    }

    private void StopAvoidingShy()
    {
        lastCry = lastShy = float.NegativeInfinity;
        lowWindup = false;
        if (microCue == "cry") microReadyUntil = 0;
        if (shotBearing == cryOrigin) alertUntil = 0;
        if (forgetAt == cryMemoryUntil) forgetAt = 0;
        NextDecision = Time.realtimeSinceStartup;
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
        if (LabApi.Features.Wrappers.Player.Get(speaker) is not { IsAlive: true } source) return;
        if (channel == VoiceChatChannel.Proximity)
        {
            float voiceRange = AudibleRange(10f);
            if ((source.Position - Player.Position).sqrMagnitude > voiceRange * voiceRange) return;
            nextVoice = now + .45f;
            Hear(source, source.Position, 10f, "voice");
            return;
        }
        if (!SharesRadio(source, out int range)) return;
        nextVoice = now + .45f;
        listeningUntil = now + profile.Range(1.4f, 3.2f) * (1f + profile.Hearing * .12f);
        Journal?.Emit("npc.sound", new { cue = "radio", range, duration = listeningUntil - now });
        NextDecision = Mathf.Min(NextDecision, now + profile.Reaction);
    }

    private bool SharesRadio(Player source, out int range)
    {
        range = -1;
        if (!UsesRadio || Receiver(Player) is not { IsUsable: true } receiver ||
            Receiver(source) is not { IsUsable: true } transmitter) return false;
        range = Mathf.Max((int)receiver.RangeLevel, (int)transmitter.RangeLevel);
        return range >= 0 && range < receiver.Base.Ranges.Length &&
            receiver.Base.Ranges[range].CheckRange(Player.Position, source.Position, out _);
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
        if (now >= nextGlance)
        {
            bool descending = now < descendingUntil;
            if (nextGlance == 0 || now > nextGlance + .55f && (Player.Position - glanceAnchor).sqrMagnitude > 2.25f)
            {
                glanceOrigin = descending ? stairHeading : Flat(Player.Camera.forward).normalized;
                glanceAnchor = Player.Position;
                glanceCount = 0;
            }
            float side = profile.Bias * (glanceCount < 3 ? 1f : -1f);
            float angle = (glanceCount % 3 == 1 ? profile.Range(135f, 152f) : profile.Range(52f, 73f)) * side;
            if (descending) angle = (glanceCount % 3) switch
            {
                0 => profile.Range(70f, 87f),
                1 => profile.Range(-72f, -53f),
                _ => profile.Range(-12f, 16f)
            };
            glanceCount = (glanceCount + 1) % 6;
            glanceDirection = Quaternion.Euler(0, angle, 0) * glanceOrigin;
            glanceStep = null;
            if (area != null && area.Room.Name != RoomName.Pocket && !Player.IsDisarmed && SightRange() > 0f)
            {
                var forward = Flat(Player.Camera.forward).normalized;
                var step = Vector3.RotateTowards(forward, glanceDirection, .6f, 0f);
                for (int i = 0; i < 2; i++)
                {
                    var ahead = Player.Position + (i == 0 ? step : forward) * 1.6f;
                    if (descending)
                    {
                        if (!FacilityMap.Floor(ahead, out var floor, 2.65f)) continue;
                        ahead = floor + Vector3.up * .95f;
                        if (!ContinuesDescent(Player.Position, ahead)) continue;
                    }
                    else if (!CanWalkDirect(Player.Position, ahead, false, null)) continue;
                    if (!CanInspect(ahead, 2.5f) || Service.Map.At(ahead) != area) continue;
                    glanceStep = ahead;
                    break;
                }
            }
            nextGlance = now + Vector3.Angle(Player.Camera.forward, glanceDirection) / profile.TurnSpeed + profile.Range(.2f, .4f);
        }
        Set(Intent.Search, glanceStep, aim: Player.Camera.position + glanceDirection * .24f);
        NextDecision = Mathf.Min(NextDecision, now + .22f);
    }

    private void CheckGoggles(float now)
    {
        if (now < nextMarker || Player.GetEffect<Scp1344>() is not { IsEnabled: true } visor || SightRange() <= 0f) return;
        nextMarker = now + 1f / 3f;
        if (!FieldTactics.MarkerTracking(Mirror.NetworkTime.time)) return;
        Scp1344HumanXrayProvider? provider = null;
        foreach (var source in VisorProviders(visor))
            if (source is Scp1344HumanXrayProvider human) { provider = human; break; }
        if (provider == null) return;
        var eye = Player.Camera;
        float limit = float.PositiveInfinity;
        Vector3 point = default;
        foreach (var target in Service.Scene)
        {
            if (target == Player || !target.IsAlive || target.RoleBase is not FpcStandardRoleBase ||
                Submerged(target) || !MayAttack(target)) continue;
            var delta = target.Position - eye.position;
            float square = delta.sqrMagnitude;
            if (square >= limit || Vector3.Dot(delta.normalized, eye.forward) < .41f ||
                !provider.GetVisibilityForTarget(target.ReferenceHub)) continue;
            point = target.Position;
            limit = square;
        }
        if (float.IsPositiveInfinity(limit)) return;
        markerPoint = point;
        markerUntil = now + .55f;
        stepMemory = false;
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

    private bool CanHuntPrey => Player.IsSCP && !evacuating && !ridingLift && Player.Role != RoleTypeId.Scp079 &&
        (Player.Role != RoleTypeId.Scp096 || CanSwing096()) && !RoundParticipants.IsCarrier(Player);

    private bool TrackingPrey(float now) =>
        quarryWeight > 0 && now < focusUntil && now < forgetAt && CanHuntPrey;

    private void RememberPrey(Player target, float now, bool same)
    {
        if (!same)
        {
            focusedEnemy = target;
            quarryWeight = PerceptionRules.QuarryWeight(profile.Boldness, profile.Intelligence,
                profile.SelfPreservation, profile.Range(0, 1));
            chaseDuration = PerceptionRules.ChaseDuration(profile.Boldness, profile.Intelligence,
                profile.Curiosity, profile.Range(0, 1));
        }
        var delta = Flat(target.Position - preyCue);
        preyDirection = same && now - lastPreyCue < .5f && delta.sqrMagnitude is > .04f and < 16f
            ? delta.normalized : Flat(target.Position - Player.Position).normalized;
        preyCue = target.Position;
        lastPreyCue = now;
        searchedAhead = false;
        focusUntil = forgetAt = now + chaseDuration;
    }

    internal void WitnessPreyDeath(Player victim, Vector3 position)
    {
        if (focusedEnemy != victim || !Player.IsAlive || !TrackingPrey(Time.realtimeSinceStartup) ||
            !CanInspect(position, 36f)) return;
        focusedEnemy = visibleEnemy = null;
        focusUntil = forgetAt = quarryWeight = 0;
        NextDecision = Time.realtimeSinceStartup;
    }

    private void FollowPreySound(Vector3 point, string cue, float now, bool human = false)
    {
        nextHear = now + profile.Range(.18f, .34f);
        if (Mathf.Abs(point.y - preyCue.y) > 3.5f) return;
        var bearing = EstimateBearing(point);
        var delta = bearing - preyCue;
        if (!PerceptionRules.MatchesTrail(now - lastPreyCue, delta.sqrMagnitude, delta.y, profile.Intelligence) ||
            random.NextDouble() > .76f + .2f * profile.Intelligence) return;
        if (delta.sqrMagnitude > .6f) preyDirection = Flat(delta).normalized;
        memory = preyCue = bearing;
        forgetAt = focusUntil;
        lastPreyCue = now;
        searchedAhead = false;
        stepMemory = false;
        if (human) HearBeyondDoor(bearing, now);
        NextDecision = Mathf.Min(NextDecision, now + profile.Reaction * .45f);
        Journal?.Emit("npc.sound", new { cue, remembered = true, pursuit = true, duration = forgetAt - now }, bearing);
    }

    private bool SearchPastContact(float now)
    {
        if (!searchedAhead)
        {
            searchedAhead = true;
            FacilityMap.Passage? next = null;
            float best = .45f;
            foreach (var edge in area!.Exits)
            {
                if (edge.Lift != null || !KnowsEntrance(edge)) continue;
                var ahead = Flat(edge.Entrance - Player.Position);
                if (ahead.sqrMagnitude > 36f || Mathf.Abs(edge.Entrance.y - Player.Position.y) > 2.5f) continue;
                float alignment = Vector3.Dot(ahead.normalized, preyDirection);
                if (alignment <= best || float.IsPositiveInfinity(Passable(edge))) continue;
                next = edge;
                best = alignment;
            }
            if (next != null)
            {
                memory = next.Across(2.4f) + Vector3.up;
                return FollowPassage(next, now, Intent.Search, true);
            }
            var probe = Player.Position + preyDirection * profile.Range(2.2f, 4f);
            if (!RecentlyFailed(probe, now) && CanWalkDirect(Player.Position, probe, false, null) &&
                Service.Map.At(probe) == area)
            {
                memory = probe;
                Set(Intent.Search, probe, true);
                return true;
            }
        }
        forgetAt = Mathf.Min(forgetAt, now + 1.3f + 1.6f * profile.Curiosity);
        LookAround(now);
        return true;
    }

    private bool InvestigatingActivity(float now) =>
        stepMemory && now < activityUntil && now < forgetAt && Player.IsSCP && !evacuating;

    private bool Investigate(float now, bool run)
    {
        if (now >= forgetAt || area == null) return false;
        Vector3 offset = memory - Player.Position;
        bool tracking = TrackingPrey(now);
        run |= InvestigatingActivity(now) && profile.Boldness + profile.Curiosity > .95f;
        if (stepMemory)
            listenAgainAt = Mathf.Max(listenAgainAt, now + 3.5f - 2f * profile.Curiosity);
        if (!tracking && RepeatingEntrance(now, offset))
        {
            if (stepMemory || !Player.IsHuman || FindGun() == null)
            {
                forgetAt = 0;
                return false;
            }
            var entrance = lastPassage!.Entrance + Vector3.up * 1.15f;
            if (ClearLine(Player.Camera.position, entrance))
            {
                forgetAt = Mathf.Min(forgetAt, now + .6f + profile.SelfPreservation);
                Set(Intent.Ambush, null, aim: entrance);
                return true;
            }
        }
        if (offset.sqrMagnitude < 2f && !(tracking && AcrossArmoryWall(memory, now)) ||
            RecentlyFailed(memory, now) || stepMemory && DistractingSteps(offset, now))
        {
            if (tracking) return SearchPastContact(now);
            forgetAt = 0;
            return false;
        }
        var end = Service.Map.At(memory);
        if (end == area || end == null && CanInspect(memory + Vector3.up * .32f, SightRange()))
        {
            Set(Intent.Search, memory, run, !run);
            return true;
        }
        if (end != null && KnowsRoom(end) && Service.Map.Route(area, end, RememberedCost) is { } route)
            return FollowPassage(route, now, Intent.Search, run);
        FacilityMap.Passage? selected = null;
        float best = .17f;
        Vector3 direction = Flat(offset).normalized;
        float confidenceRange = 12f + 6f * profile.Curiosity;
        bool distantCue = memory != lastObservation && offset.sqrMagnitude > confidenceRange * confidenceRange;
        foreach (var edge in area.Exits)
        {
            if (edge.Lift != null || !KnowsEntrance(edge)) continue;
            float alignment = Vector3.Dot(direction, Flat(edge.Entrance - Player.Position).normalized);
            if (distantCue && (IsRecentReverse(edge, now) || recentDoors.RepeatCost(edge, now) > 14f)) continue;
            if (alignment <= best || float.IsPositiveInfinity(Passable(edge))) continue;
            best = alignment;
            selected = edge;
        }
        if (selected != null) return FollowPassage(selected, now, Intent.Search, run);
        if (tracking) return SearchPastContact(now);
        if (stepMemory || distantCue)
        {
            forgetAt = 0;
            return false;
        }
        var glance = Player.Camera.position + direction * .5f;
        Set(Intent.Search, null, quiet: true, aim: glance);
        forgetAt = Mathf.Min(forgetAt, now + .75f);
        return true;
    }

    private bool RepeatingEntrance(float now, Vector3 direction)
    {
        if (lastPassage is not { Lift: null } entry || entry.To != area || now - lastPassageAt > 4f ||
            recentDoors.RepeatCost(entry, now) <= 14f) return false;
        var toward = Flat(entry.Entrance - Player.Position);
        return TransitRules.BackThroughDoor(toward.sqrMagnitude, Vector3.Dot(toward, Flat(direction)));
    }

    private bool DistractingSteps(Vector3 offset, float now)
    {
        if (InvestigatingActivity(now) && Mathf.Abs(offset.y) < 3.5f && !approachLocked &&
            travel?.Lift == null && area?.Room.Name != RoomName.LczAirlock) return false;
        if (checkpointDestination.HasValue || area?.Room.Name == RoomName.LczAirlock) return true;
        if (travel != null && travel.From == area && now < travelUntil && (travel.Lift != null || approachLocked ||
            (travel.Entrance - Player.Position).sqrMagnitude < 12.25f)) return true;
        if (now - lastPassageAt < 5f && lastPassage is { } entry && entry.To == area &&
            Vector3.Dot(Flat(offset), Flat(entry.Entrance - Player.Position)) > 0) return true;
        float distance = Flat(offset).magnitude;
        if (distance < 4f && Mathf.Abs(offset.y) < 2.5f) return false;
        if (learnedPath != null && learnedArea == area && pathDirection > 0 ||
            Mathf.Abs(offset.y) > 4f || distance > (Player.IsSCP ? 23f : 13f) + profile.Curiosity * 8f) return true;
        return travel != null && travel.From == area &&
            Vector3.Dot(Flat(offset).normalized, Flat(travel.Entrance - Player.Position).normalized) < -.15f;
    }

    private bool BreakStalemate(Player enemy, float now)
    {
        float gap = Vector3.Distance(Player.Position, enemy.Position);
        if (enemy != blockedTarget || gap < bestGap - .65f || gap < 2.2f || FollowingWindowRoute(now) || PursuitJumpActive ||
            TrackingPrey(now) && (Player.Position - lastAdvance).sqrMagnitude > 9f)
        {
            lastAdvance = Player.Position;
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

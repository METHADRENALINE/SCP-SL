using System.Collections.Generic;
using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using MapGeneration;
using Methadrenaline.Server;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly HashSet<FacilityMap.Passage> travelled = new();
    private readonly Queue<FacilityMap.Area> roomsToSearch = new();
    private readonly Dictionary<FacilityMap.Area, (FacilityMap.Passage? First, int Steps)> routes = new();
    private FacilityMap.Passage? travel;
    private FacilityZone travelZone;
    private FacilityZone? roamingZone;
    private FacilityZone? checkpointDestination;
    private float roamAfter, reconsiderRoamAt;
    private float travelUntil, travelLimit, travelClosest, nextRecall;
    private readonly HashSet<FacilityMap.Area> knownGenerators = new();
    private readonly HashSet<Generator> seenGenerators = new();
    private readonly Dictionary<FacilityMap.Area, float> lastSweep = new();
    private Vector3? searchCorner;
    private readonly Vector3[] surveyTrail = new Vector3[10];
    private readonly DoorTransitPolicy<DoorVariant> surveyedDoors = new();
    private DoorVariant? surveyDoor;
    private int surveySteps;
    private Vector3? surveyGoal;
    private float descendingUntil, nextStairScan, stairProgressAt;
    private Vector3 stairPosition, stairHeading;
    private bool knowsServerStairs;
    private float climbingUntil, retryClimb;
    private float surveyUntil, surveyBlockedAt, surveyDoorGap;
    private KeycardItem? carriedMap;
    private readonly Dictionary<ushort, bool> mapInterest = new();
    private bool alternateGate, tunesWeapons, jumpsRailings, closesGates;
    private FacilityMap.Area? armoryDetour;
    private float armoryUntil, nextArmorySearch;
    private enum CardGoal { Checkpoint, Gate, O5 }
    private CardGoal cardGoal;
    private readonly HashSet<FacilityZone> learnedZones = new();
    private FacilityZone? readingZone;
    private float readingSince, nextMapEquip;
    private float searchDeadline, inspectLandingUntil;
    private FacilityMap.Area? inspectLanding;
    private bool seeksWeapon, likesRefining, willArmWarhead, fightsRivalCivilians, sawComputer;

    private void StartExploring()
    {
        ResetTrail();
        carriedMap = null;
        InterruptMapReading();
        nextMapEquip = 0;
        mapInterest.Clear();
        armoryDetour = null;
        armoryUntil = nextArmorySearch = 0;
        alternateGate = random.NextDouble() < .05f + .05f * profile.Curiosity;
        tunesWeapons = random.NextDouble() < .17f + .3f * profile.Curiosity + .15f * profile.Intelligence;
        jumpsRailings = random.NextDouble() < .27f + .53f * profile.Boldness - .18f * profile.SelfPreservation;
        closesGates = random.NextDouble() < .1f + .3f * profile.SelfPreservation;
        double ambition = random.NextDouble() + .2f * (profile.Curiosity + profile.Intelligence - 1.1f);
        if (Player.Role == RoleTypeId.ClassD)
            ambition += .14f * profile.Intelligence + .09f * profile.Boldness;
        cardGoal = ambition < .48 ? CardGoal.Checkpoint : ambition < .85 ? CardGoal.Gate : CardGoal.O5;
        candyRoom = null;
        nextCandyVisit = 0;
        inspectLanding = null;
        inspectLandingUntil = 0;
        searchCorner = null;
        surveyedDoors.Reset();
        surveyDoor = null;
        surveyGoal = null;
        surveySteps = 0;
        knowsServerStairs = false;
        climbingUntil = retryClimb = 0;
        surveyBlockedAt = surveyDoorGap = 0;
        surfaceUntil = surfaceScan = nextEscapeScan = 0;
        surfaceStep = null;
        surfacePatrol.Reset();
        ResetBeamResponse();
        routes.Clear();
        roomsToSearch.Clear();
        travel = null;
        roamingZone = null;
        checkpointDestination = null;
        roamAfter = 0;
        travelUntil = travelLimit = nextRecall = 0;
        travelClosest = float.PositiveInfinity;
        seeksWeapon = random.NextDouble() < .12f + .39f * profile.Boldness + .18f * profile.SelfPreservation;
        likesRefining = random.NextDouble() < .22f + .4f * profile.Curiosity + .18f * profile.Intelligence;
        if (Player.Role == RoleTypeId.ClassD && cardGoal == CardGoal.O5)
        {
            likesRefining |= random.NextDouble() < .5f + .35f * profile.Intelligence;
            seeksWeapon |= random.NextDouble() < .36f + .5f * profile.Boldness;
        }
        willArmWarhead = RoundParticipants.Mode is not ("hideandseek" or "paravoz" or "escort") &&
            random.NextDouble() < .07f + .24f * profile.Boldness + .1f * profile.Curiosity;
        fightsRivalCivilians = random.NextDouble() < .15f + .52f * profile.Boldness - .18f * profile.SelfPreservation;
    }

    private void EnterRoom(FacilityMap.Area? previous, FacilityMap.Area here, float now)
    {
        if (previous?.Room != here.Room || ridingLift) ResetTrail();
        Journal?.Enter(here, previous);
        visited[here] = now;
        scanUntil = now + (here.Room.Name switch
        {
            RoomName.LczCheckpointA or RoomName.LczCheckpointB when Player.IsHuman && !evacuating &&
                !Carries(DoorPermissionFlags.Checkpoints) => profile.Range(1.7f, 3f),
            RoomName.LczCheckpointA or RoomName.LczCheckpointB or RoomName.HczCheckpointA or RoomName.HczCheckpointB or
            RoomName.HczCheckpointToEntranceZone or RoomName.EzGateA or RoomName.EzGateB or
                RoomName.HczRampTunnel => profile.Range(9f, 12f),
            _ => profile.Range(4f, 6f)
        });
        nextGlance = 0;
        descendingUntil = nextStairScan = stairProgressAt = 0;
        if (here.Room.Name != RoomName.HczServers || previous == null || previous.Room != here.Room || ridingLift)
        {
            knowsServerStairs = false;
            climbingUntil = retryClimb = 0;
        }
        else if (here.Center.y < previous.Center.y &&
            here.Room.transform.InverseTransformPoint(Player.Position).z < -4.5f)
            knowsServerStairs = true;
        stairHeading = Vector3.zero;
        surveyDoor = null;
        surveyGoal = null;
        surveySteps = 0;
        surveyBlockedAt = surveyDoorGap = 0;
        bool insideCheckpoint = here.Room.Name == RoomName.HczCheckpointToEntranceZone;
        if (insideCheckpoint && previous?.Room.Name != here.Room.Name)
            checkpointDestination = travelZone != previous?.Room.Zone && travel?.To == here ? travelZone : roamingZone;
        bool completedCheckpoint = !insideCheckpoint && checkpointDestination == here.Room.Zone;
        if (!insideCheckpoint) checkpointDestination = null;
        if (!insideCheckpoint && (previous?.Room.Zone != here.Room.Zone || completedCheckpoint))
        {
            roamingZone = null;
            roamAfter = now + profile.Range(12f, 28f);
        }
        searchCorner = null;
        if (previous != null && previous != here)
        {
            var used = passage?.From == previous && passage.To == here ? passage :
                previous.Exits.Find(e => e.To == here && e.Lift == null);
            if (used != null)
            {
                if (used.Lift == null) RememberPassage(used, now);
                travelled.Add(used);
                foreach (var back in here.Exits)
                {
                    if (back.To != previous || (used.Lift != null ? used.Lift != back.Lift : used.Door != back.Door)) continue;
                    travelled.Add(back);
                    if (Intent == Intent.Retreat && !beamResponse.Withdrawing && !evacuating && here.Room.Shape != RoomShape.Endroom)
                    {
                        float caution = TransitRules.RetreatDelay(profile.SelfPreservation, profile.Boldness,
                            recentDoors.RepeatCost(back, now), profile.Range(0, 1));
                        avoid.TryGetValue(back, out float blockedUntil);
                        avoid[back] = Mathf.Max(blockedUntil, now + caution);
                    }
                }
            }
        }
        if (storage != null && !here.Storage.Contains(storage)) storage = null;
        if (now < nextRecall || HoldingMap()) return;
        nextRecall = now + 30f;
        FacilityMap.Area? oldest = null;
        float cutoff = now - 75f;
        foreach (var room in visited)
            if (room.Key != here && room.Key != previous && room.Value < cutoff && !learnedZones.Contains(room.Key.Room.Zone))
                (oldest, cutoff) = (room.Key, room.Value);
        foreach (var room in recognized)
            if (room.Key != here && room.Key != previous && !visited.ContainsKey(room.Key) && room.Value < cutoff &&
                !learnedZones.Contains(room.Key.Room.Zone))
                (oldest, cutoff) = (room.Key, room.Value);
        if (oldest == null || random.NextDouble() >= .15 - .05 * profile.Intelligence) return;
        ForgetRoom(oldest);
        visited.Remove(oldest);
        knownGenerators.Remove(oldest);
        seenGenerators.RemoveWhere(g => !g.Base || Service.Map.At(g.Base.transform.position) == oldest);
        lastSweep.Remove(oldest);
        if (observed914 == oldest) observed914 = null;
        travelled.RemoveWhere(link => link.From == oldest || link.To == oldest);
    }

    internal void InterruptMapReading() => readingZone = null;

    private bool HoldingMap() => Player.CurrentItem is { } item && RoundParticipants.IsSiteMap(item.Type, item.Serial);

    private void ReadMap(FacilityMap.Area? here, float now)
    {
        if (here == null || here.Room.Zone is not (FacilityZone.LightContainment or FacilityZone.HeavyContainment or FacilityZone.Entrance) ||
            learnedZones.Contains(here.Room.Zone) || !HoldingMap())
        {
            InterruptMapReading();
            return;
        }
        if (readingZone != here.Room.Zone)
        {
            readingZone = here.Room.Zone;
            readingSince = now;
        }
        else if (now - readingSince > 30f)
        {
            learnedZones.Add(here.Room.Zone);
            Journal?.Emit("npc.learned_zone", new { zone = here.Room.Zone.ToString() });
            InterruptMapReading();
        }
    }

    private bool KnowsPassage(FacilityMap.Passage edge) => travelled.Contains(edge) || identified.Contains(edge) ||
        edge.From.Room.Zone == edge.To.Room.Zone && learnedZones.Contains(edge.From.Room.Zone);

    private void ReadWhileWalking(float now)
    {
        if (carriedMap == null || Player.CurrentItem == carriedMap || now < nextMapEquip || area == null ||
            learnedZones.Contains(area.Room.Zone) || area.Room.Zone is not (FacilityZone.LightContainment or FacilityZone.HeavyContainment or FacilityZone.Entrance) ||
            Intent is not (Intent.Search or Intent.Explore or Intent.Escape or Intent.Patrol) || visibleEnemy != null ||
            now < threatenUntil || evacuating || Player.IsDisarmed || innerBarrier != null && now < readerUntil ||
            passage?.Door is { TargetState: false } door && (door.transform.position - Player.Position).sqrMagnitude < 16f) return;
        Equip(carriedMap, now);
        nextMapEquip = now + 2f;
    }

    private bool Carries(DoorPermissionFlags permission)
    {
        if (RoundParticipants.HasLockPicker(Player)) return true;
        foreach (var card in cards)
        {
            if (card.Type == ItemType.SurfaceAccessPass && permission == DoorPermissionFlags.ExitGates) return true;
            if ((card.Permissions & permission) == permission) return true;
        }
        return false;
    }

    private bool VisitKnownArmory(float now)
    {
        if (area == null || evacuating || now < threatenUntil || DecontaminationWarning &&
            area.Room.Zone == FacilityZone.LightContainment) return false;
        if (area.Room.Zone == FacilityZone.HeavyContainment && now >= nextArmorySearch &&
            armoryDetour == null && Player.Health >= Player.MaxHealth * .5f && !WarheadWarning)
        {
            foreach (var edge in area.Exits)
            {
                if (!KnowsPassage(edge) || edge.To.Room.Name is not (RoomName.Hcz127 or RoomName.HczMicroHID) ||
                    IsRecentReverse(edge, now) || float.IsPositiveInfinity(Passable(edge)) ||
                    lastSweep.TryGetValue(edge.To, out float swept) && now - swept < 48f) continue;
                bool micro = edge.To.Room.Name == RoomName.HczMicroHID;
                if (!WantsSupply(micro ? ItemType.MicroHID : ItemType.GunSCP127) ||
                    !Carries(micro ? DoorPermissionFlags.ArmoryLevelThree : DoorPermissionFlags.ContainmentLevelThree) ||
                    InterestIn(edge, now) <= 0f) continue;
                armoryDetour = edge.To;
                armoryUntil = now + 22f;
                nextArmorySearch = now + 36f;
                break;
            }
        }
        if (armoryDetour?.Room.Name is not (RoomName.Hcz127 or RoomName.HczMicroHID) &&
            (!seeksWeapon || !Carries(DoorPermissionFlags.ArmoryLevelOne) || FindGun() != null)) return false;
        if (armoryDetour != null && (now >= armoryUntil || armoryDetour.Room.Zone != area.Room.Zone))
        {
            armoryDetour = null;
            return false;
        }
        if (armoryDetour == null)
        {
            if (now < nextArmorySearch) return false;
            nextArmorySearch = now + 3f;
            var name = area.Room.Zone == FacilityZone.HeavyContainment ? RoomName.HczArmory : RoomName.LczArmory;
            foreach (var edge in area.Exits)
                if (KnowsPassage(edge) && edge.To.Room.Name == name && !float.IsPositiveInfinity(Passable(edge)))
                { armoryDetour = edge.To; break; }
            if (armoryDetour == null)
                foreach (var place in visited.Keys)
                    if (place.Room.Name == name && place.Room.Zone == area.Room.Zone &&
                        (place == area || Service.Map.Route(area, place, RememberedCost) != null))
                    { armoryDetour = place; break; }
            if (armoryDetour == null) return false;
            armoryUntil = now + 20f;
            nextArmorySearch = now + 85f;
        }
        if (area == armoryDetour)
        {
            if (TryLoot(now, false) || TryLocker(now) || SweepForSupplies(now)) return true;
            armoryDetour = null;
            return false;
        }
        var next = Service.Map.Route(area, armoryDetour, RoutingCost);
        if (next != null) return FollowPassage(next, now, Intent.Loot, true);
        armoryDetour = null;
        return false;
    }

    private bool SweepForSupplies(float now)
    {
        if (area == null || Player.IsDisarmed ||
            area.Room.Name is RoomName.LczClassDSpawn or RoomName.HczCheckpointToEntranceZone or RoomName.LczAirlock) return false;
        if (LocalTrail() is { } map) return TryScoutRoom(map, now);
        if (searchCorner is { } cornerGoal)
        {
            if (now < searchDeadline && !RecentlyFailed(cornerGoal, now) && (cornerGoal - Player.Position).sqrMagnitude > 2.6f)
            { Set(Intent.Search, cornerGoal); return true; }
            if ((cornerGoal - Player.Position).sqrMagnitude <= 2.6f) lastSweep[area] = now;
            searchCorner = null;
            return false;
        }
        bool landing = area == inspectLanding && now < inspectLandingUntil;
        bool interested = landing || area.Room.Name switch
        {
            RoomName.Hcz096 => !Carries(DoorPermissionFlags.ExitGates),
            RoomName.LczArmory => seeksWeapon && FindGun() == null,
            RoomName.Lcz914 => !Carries(DoorPermissionFlags.Checkpoints),
            _ => preferences.TryGetValue(area, out float interest) && interest < profile.Curiosity * .31f
        };
        if (!interested || lastSweep.TryGetValue(area, out float last) && now - last < (landing ? 3f : 60f)) return false;
        Vector3? best = null;
        float distance = 16f * 16f;
        foreach (var door in area.InternalDoors)
        {
            if (!door || HasBlockingLock(door) || !door.TargetState && !HasAccess(door.PermissionsPolicy, door)) continue;
            var doorPoint = door.transform.position + Vector3.up;
            float gap = (doorPoint - Player.Camera.position).sqrMagnitude;
            if (gap >= distance || !InView(doorPoint - Player.Camera.position)) continue;
            if (Physics.Linecast(Player.Camera.position, doorPoint, out var hit,
                PlayerRoles.FirstPersonControl.FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) &&
                hit.collider.GetComponentInParent<DoorVariant>() != door) continue;
            Vector3 forward = door.transform.forward;
            if (Vector3.Dot(Player.Position - door.transform.position, forward) > 0) forward = -forward;
            if (FacilityMap.StandingFloor(door.transform.position + forward * 2f, out var interior))
            { best = interior; distance = gap; }
        }
        if (!best.HasValue)
        {
            foreach (var point in Service.Map.Places(area))
            {
                float gap = (Player.Position - point).sqrMagnitude;
                if (gap < 9f || gap > 225f || RecentlyFailed(point, now) ||
                    !InView(point + Vector3.up - Player.Camera.position) ||
                    !ClearLine(Player.Camera.position, point + Vector3.up)) continue;
                if (!best.HasValue || gap > distance) { best = point; distance = gap; }
            }
        }
        if (!best.HasValue) return false;
        travel = null;
        lastSweep[area] = now;
        searchCorner = best;
        searchDeadline = landing ? Mathf.Min(inspectLandingUntil, now + 7f) : now + 10f;
        leaveAfter = landing ? inspectLandingUntil : searchDeadline;
        Set(Intent.Search, best);
        return true;
    }

    private FacilityZone RoamingDestination(float now)
    {
        FacilityZone current = area!.Room.Zone;
        if (checkpointDestination is FacilityZone.HeavyContainment or FacilityZone.Entrance)
            return checkpointDestination.Value;
        if (current == FacilityZone.Surface) return FacilityZone.Entrance;
        if (now < roamAfter) return current;
        if (roamingZone.HasValue && now < reconsiderRoamAt && !(DecontaminationWarning && roamingZone == FacilityZone.LightContainment))
            return roamingZone.Value;
        reconsiderRoamAt = now + profile.Range(55f, 85f);
        roamingZone = current == FacilityZone.HeavyContainment
            ? (!DecontaminationWarning && random.NextDouble() < .35 ? FacilityZone.LightContainment : FacilityZone.Entrance)
            : FacilityZone.HeavyContainment;
        return roamingZone.Value;
    }

    private bool Advance(float now, FacilityZone desiredZone, Intent intent, bool run)
    {
        if (area == null) return false;
        if (climbingUntil > 0 && area.Room.Name == RoomName.HczServers &&
            !approachLocked && !crossing && !ridingLift && ClimbServerStairs(now, intent, run)) return true;
        if (travel?.From == area)
        {
            float remaining = Vector3.Distance(Player.Position, travel.Entrance);
            if (remaining + 1f < travelClosest)
            {
                travelClosest = remaining;
                travelUntil = Mathf.Min(travelLimit, Mathf.Max(travelUntil, now + (travel.Lift == null ? 9f : 22f)));
            }
        }
        if (travel?.From != area || desiredZone != travelZone || now >= travelUntil || float.IsPositiveInfinity(Passable(travel)))
        {
            if (travel?.From == area && now >= travelUntil) avoid[travel] = now + 14f;
            travel = ChoosePassage(now, desiredZone, intent);
            travelZone = desiredZone;
            travelClosest = float.PositiveInfinity;
            travelLimit = now + 90f;
            travelUntil = now + (travel?.Lift != null ? 48f : 10f);
        }
        if (!approachLocked && !crossing && !ridingLift && area.Room.Zone != FacilityZone.Surface &&
            (travel == null || SurveyBeforeReturning(travel, now, desiredZone)))
        {
            travel = null;
            SurveyRoom(now, intent, run);
            return true;
        }
        surveyDoor = null;
        surveyGoal = null;
        if (travel == null) return false;
        return FollowPassage(travel, now, intent, run);
    }

    private bool SurveyBeforeReturning(FacilityMap.Passage edge, float now, FacilityZone desiredZone)
    {
        if (!IsRecentReverse(edge, now) || evacuating && KnowsPassage(edge) && edge.To.Room.Zone == desiredZone)
            return false;
        if (edge.From.Room.Shape == RoomShape.Endroom && !LeadsToZone(edge.From.Room.Name, desiredZone))
            return false;
        float extra = edge.Lift != null || evacuating ? 0f : TransitRules.SearchExtension(recentDoors.RepeatCost(edge, now));
        return now < scanUntil + extra || surveyGoal is { } point && now < surveyUntil &&
            (point - Player.Position).sqrMagnitude > 2.1f;
    }

    private void SurveyRoom(float now, Intent intent, bool run)
    {
        var position = Player.Position;
        if (area!.Room.Name == RoomName.HczServers && !approachLocked && !crossing && !ridingLift &&
            ClimbServerStairs(now, intent, run)) return;
        if (surveyDoor is { } used && surveyGoal is { } through && (position - through).sqrMagnitude <= 2.1f)
        {
            surveyedDoors.Record(used, now);
            surveyDoor = null;
        }
        if (now < descendingUntil && position.y - area!.Center.y <= 1.65f) descendingUntil = 0;
        if (area!.Room.Name == RoomName.Lcz173 && position.y - area.Center.y > 1.65f &&
            now >= nextStairScan && SightRange() > 0f)
        {
            nextStairScan = now + (now < descendingUntil ? .14f : .35f);
            if (stairProgressAt == 0 || (position - stairPosition).sqrMagnitude > .64f)
            {
                stairPosition = position;
                stairProgressAt = now;
            }
            else if (now - stairProgressAt > 3f && now < descendingUntil && surveyGoal is { } stalled)
            {
                ForgetGoal(stalled, now, "stair_landing");
                surveyGoal = null;
                stairProgressAt = now;
            }
            if ((VisibleDescent(position, now) ?? VisibleStairTurn(position, now)) is { } stair)
            {
                if (passage != null) RefreshRoute();
                surveyDoor = null;
                surveyGoal = stair;
                surveyDoorGap = 0;
                surveyUntil = now + 2.5f;
                stairHeading = Flat(stair - position).normalized;
                descendingUntil = now + 9f;
                nextGlance = 0;
                leaveAfter = Mathf.Max(leaveAfter, surveyUntil);
                Set(intent, stair, run, aim: stair + Vector3.up * .55f);
                return;
            }
        }
        if (area.Room.Name is RoomName.Hcz049 or RoomName.Hcz106 && RecallLocalRoute(position, now) is { } landmark)
        {
            if (passage != null) RefreshRoute();
            surveyDoor = null;
            surveyGoal = landmark;
            surveyDoorGap = 0;
            surveyUntil = now + 2f;
            leaveAfter = Mathf.Max(leaveAfter, surveyUntil);
            Set(intent, landmark, run);
            return;
        }
        Vector3? continuing = null;
        if (surveyGoal is { } goal && now < surveyUntil && !RecentlyFailed(goal, now) &&
            (goal - position).sqrMagnitude > (now < descendingUntil ? .36f : 2.1f))
        {
            float gap = Vector3.Distance(position, goal);
            if (gap + .6f < surveyDoorGap)
            {
                surveyDoorGap = gap;
                surveyUntil = Mathf.Max(surveyUntil, now + 4f);
                leaveAfter = Mathf.Max(leaveAfter, surveyUntil);
            }
            if (surveyDoorGap > 0 || area.Room.Name != RoomName.Hcz049)
            {
                Set(intent, goal, run, aim: now < descendingUntil ? goal + Vector3.up * .55f : null);
                return;
            }
            continuing = goal;
        }

        if (!continuing.HasValue && surveyGoal is { } previous) Remember(previous);
        surveyDoor = null;
        surveyGoal = null;
        surveyDoorGap = 0;
        if (passage != null) RefreshRoute();
        if (SightRange() <= 0f) { LookAround(now); return; }
        if (!continuing.HasValue) Remember(position);
        var eye = Player.Camera;
        var forward = Flat(eye.forward).normalized;
        float best = float.NegativeInfinity, actionTime = 0f;
        if (area.Room.Name == RoomName.HczRampTunnel)
        {
            var frame = area.Room.transform;
            Vector3 foot = frame.TransformPoint(RampTunnelRoute.StairFoot);
            Vector3 landing = frame.TransformPoint(RampTunnelRoute.StairLanding);
            Vector3 top = frame.TransformPoint(RampTunnelRoute.RampTop);
            float interest = 7f + 3f * profile.Curiosity;
            if (CanInspect(top + Vector3.up, 13f)) Consider(top, interest);
            if (position.y < landing.y + .5f)
            {
                if (CanInspect(landing + Vector3.up, 12f) ||
                    CanInspect(Vector3.Lerp(foot, landing, .45f) + Vector3.up, 9f))
                    Consider(landing, interest + 2f, 2f);
                else if (CanInspect(foot + Vector3.up, 9f)) Consider(foot, interest);
            }
        }
        foreach (var door in area.InternalDoors)
        {
            if (area.Room.Name == RoomName.LczClassDSpawn) break;
            if (!door || !SeesDoorway(door, door.transform.position)) continue;
            bool closed = !door.TargetState && !DoorIsBroken(door);
            if (closed && !CanPhaseDoor(door) && !CanForceDoor(door))
            {
                var reader = Service.Map.ReaderFor(door);
                if (HasBlockingLock(door) || HasBlockingLock(reader) ||
                    !CanBreach(door) && !HasAccess(reader.PermissionsPolicy, reader)) continue;
            }
            var center = door.transform.position;
            var direction = Flat(door.transform.forward).normalized;
            if (Vector3.Dot(position - center, direction) > 0) direction = -direction;
            bool checkpoint = Service.Map.ReaderFor(door) is Interactables.Interobjects.CheckpointDoor;
            float interest = checkpoint || area.Room.Name == RoomName.Hcz049 ? 10f : closed ? 4f : 2f;
            if (!evacuating && !checkpoint) interest -= surveyedDoors.RepeatCost(door, now);
            Consider(center + direction * 1.8f, interest, closed && checkpoint ? 5f : 2f, door);
        }
        if (continuing.HasValue && !surveyGoal.HasValue)
        {
            surveyGoal = continuing;
            Set(intent, continuing, run);
            return;
        }
        foreach (var spot in Service.Map.Places(area))
            if (Mathf.Abs(position.y - spot.y) <= 3f && CanInspect(spot + Vector3.up, 16f)) Consider(spot, 0f);

        for (int step = -2; step <= 2; step++)
        {
            var direction = Quaternion.Euler(0, 29f * step, 0) * forward;
            float distance = Physics.Raycast(eye.position, direction, out var hit, 7f,
                FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) ? hit.distance - .68f : 7f;
            for (; distance >= 1.8f; distance -= 1.65f)
            {
                if (!FacilityMap.StandingFloor(position + direction * distance, out var point) ||
                    Service.Map.At(point + Vector3.up) != area || !CanInspect(point + Vector3.up, 8f)) continue;
                Consider(point, 0f);
                break;
            }
        }
        if (surveyGoal is not { } target)
        {
            if (surveyBlockedAt == 0) surveyBlockedAt = now;
            else if (now - surveyBlockedAt > 2.5f) surveySteps = 0;
            LookAround(now);
            return;
        }
        surveyBlockedAt = 0;
        float distanceToTarget = Vector3.Distance(position, target);
        if (actionTime > 0) surveyDoorGap = distanceToTarget;
        surveyUntil = now + 2.4f + distanceToTarget / 3f + actionTime;
        leaveAfter = Mathf.Max(leaveAfter, surveyUntil);
        Set(intent, target, run);

        void Remember(Vector3 spot)
        {
            if (surveySteps > 0 && (surveyTrail[(surveySteps - 1) % surveyTrail.Length] - spot).sqrMagnitude < 2.25f) return;
            surveyTrail[surveySteps++ % surveyTrail.Length] = spot;
        }

        void Consider(Vector3 point, float bonus, float interactionTime = 0f, DoorVariant? via = null)
        {
            if (now < descendingUntil)
            {
                point.y += .95f;
                if (!ContinuesDescent(position, point)) return;
            }
            Vector3 offset = Flat(point - position);
            if (offset.sqrMagnitude < 2.9f || RecentlyFailed(point, now)) return;
            if (via == null && lastPassage is { Lift: null } entry && entry.To == area &&
                now - lastPassageAt < 15f && recentDoors.RepeatCost(entry, now) > 14f)
            {
                var towardDoor = Flat(entry.Entrance - position);
                bonus -= 4f * Vector3.Dot(offset.normalized, towardDoor.normalized);
            }
            float novelty = 36f;
            for (int i = 0; i < surveySteps && i < surveyTrail.Length; i++)
                novelty = Mathf.Min(novelty, (surveyTrail[i] - point).sqrMagnitude);
            if (novelty < 3f) return;
            float score = bonus + Mathf.Sqrt(novelty) + Vector3.Dot(offset.normalized, forward) * 2.6f +
                Mathf.Min(8f, offset.magnitude) * .32f + profile.Range(0, 1.3f);
            if (score <= best) return;
            best = score;
            surveyGoal = point;
            surveyDoor = via;
            actionTime = interactionTime;
        }
    }

    private bool ClimbServerStairs(float now, Intent intent, bool run)
    {
        var frame = area!.Room.transform;
        var position = Player.Position;
        var local = frame.InverseTransformPoint(position);
        if (local.y >= .7f)
        {
            climbingUntil = 0;
            return false;
        }
        if (now < retryClimb || SightRange() <= 0f) return false;
        float lane = profile.Bias * .13f;
        var foot = frame.TransformPoint(new Vector3(.65f, -3.55f, -5.7f + lane));
        if (climbingUntil == 0)
        {
            if (local.y > -2.25f) return false;
            if (!knowsServerStairs)
            {
                var tread = foot - frame.right * 1.4f;
                if (!CanInspect(tread, 10f) || !FacilityMap.Floor(tread, out var top) ||
                    !FacilityMap.Floor(foot, out var bottom) || top.y - bottom.y < .35f) return false;
                knowsServerStairs = true;
            }
            if (!evacuating && (now < scanUntil || area == inspectLanding && now < inspectLandingUntil) ||
                RecentlyFailed(foot, now)) return false;
            climbingUntil = now + 16f;
            stairProgressAt = now;
            stairPosition = position;
        }
        if (stairProgressAt == 0 || (position - stairPosition).sqrMagnitude > .64f)
        {
            stairPosition = position;
            stairProgressAt = now;
        }
        if (now > climbingUntil || now - stairProgressAt > 3f)
        {
            climbingUntil = 0;
            retryClimb = now + 9f;
            return false;
        }
        var target = foot;
        bool onSteps = local.z < -4.94f && local.x < 1.2f || local.x < -3.85f && local.y > -1.3f;
        if (onSteps)
        {
            float x = -4.55f + lane;
            bool turn = local.x <= x + .56f;
            var landing = frame.TransformPoint(turn
                ? new Vector3(x, local.y, -1.9f)
                : new Vector3(x, local.y, -5.7f + lane));
            var probe = Vector3.MoveTowards(position, landing, 1.24f);
            if (!FacilityMap.Floor(probe, out var step, 2.2f)) return false;
            target = step + Vector3.up * .95f;
            if (target.y < position.y - .24f || !CanWalkDirect(position, target, false, null)) return false;
        }
        if (passage != null) RefreshRoute();
        travel = null;
        surveyDoor = null;
        surveyGoal = null;
        leaveAfter = Mathf.Max(leaveAfter, now + 1.5f);
        Set(intent, target, run, aim: target + Vector3.up * .45f);
        if (onSteps)
        {
            goalArea = area;
            plannedGoal = target;
            rescanRoute = now + .65f;
        }
        return true;
    }

    private bool ContinuesDescent(Vector3 from, Vector3 to) =>
        to.y <= from.y + .09f && Vector3.Dot(Flat(to - from).normalized, stairHeading) > -.45f &&
        CanWalkDirect(from, to, false, null);

    private Vector3? VisibleStairTurn(Vector3 position, float now)
    {
        var frame = area!.Room.transform;
        var lip = frame.TransformPoint(new Vector3(-6.75f, 12.1f, -.9f));
        if (position.y < lip.y || !CanInspect(lip, 6f) || !FacilityMap.Floor(lip, out var tread, 2f)) return null;
        var turn = lip - frame.forward * 1.28f + frame.right * profile.Bias * .09f;
        if (Flat(turn - position).sqrMagnitude < .32f || !CanInspect(turn, 6f) ||
            !FacilityMap.StandingFloor(turn, out var floor, 2f) || floor.y - tread.y < .1f) return null;
        var stand = floor + Vector3.up * .95f;
        return !RecentlyFailed(stand, now) && CanWalkDirect(position, stand, false, null) ? stand : null;
    }

    private Vector3? VisibleDescent(Vector3 position, float now)
    {
        var forward = Flat(Player.Camera.forward).normalized;
        Vector3? best = null;
        float bestScore = float.NegativeInfinity;
        for (int step = -4; step <= 4; step++)
        {
            var direction = Quaternion.Euler(0, 16f * step, 0) * forward;
            for (float reach = 1.05f; reach <= 5f; reach += .95f)
            {
                if (!FacilityMap.Floor(position + direction * reach, out var floor, 2.65f)) continue;
                var point = floor + Vector3.up * .95f;
                float drop = position.y - point.y;
                if (drop < .16f) continue;
                float score = drop + reach * .035f - Mathf.Abs(step) * .045f;
                if (score <= bestScore || !CanInspect(point, 6f) || RecentlyFailed(point, now) ||
                    !CanWalkDirect(position, point, false, null)) continue;
                best = point;
                bestScore = score;
            }
        }
        return best;
    }

    private Vector3? RecallLocalRoute(Vector3 position, float now)
    {
        var frame = area!.Room.transform;
        if (learnedArea == area && learnedPath != null && pathDirection > 0) return learnedDestination;
        if (now < nextLearnedPath || SightRange() <= 0f) return null;
        var local = frame.InverseTransformPoint(position);
        foreach (var route in DemonstratedPath.All)
        {
            if (route.Room != area.Room.Name || route == failedPath && now < failedPathUntil) continue;
            var path = route.Spine;
            var end = path[path.Length - 1];
            if ((local - end).sqrMagnitude < 9f || RecentlyFailed(frame.TransformPoint(end), now)) continue;
            for (int i = 0; i < path.Length - 1; i++)
            {
                var delta = path[i] - local;
                if (Mathf.Abs(delta.y) > .85f || delta.sqrMagnitude > (i == 0 ? 25f : 3.24f)) continue;
                var node = frame.TransformPoint(path[i]);
                if (delta.sqrMagnitude < 2.25f ? ClearLine(Player.Camera.position, node) : CanInspect(node, 5f))
                    return frame.TransformPoint(end);
            }
        }
        return null;
    }

    private bool FollowPassage(FacilityMap.Passage travel, float now, Intent intent, bool run)
    {
        if (passage != travel)
        {
            if (crossing || ridingLift || approachLocked) return true;
            passage = travel;
            repath = stuckSince = useAfter = 0;
            liftSince = now;
            footpath.Reset();
        }
        goalArea = travel.To;
        plannedGoal = travel.Lift != null ? travel.LandingExit :
            travel.Door != null || travel.Opening != null ? travel.Across(2.4f) : Service.Map.Anchor(travel.To);
        Set(intent, plannedGoal, run);
        rescanRoute = now + 1.5f;
        return true;
    }

    private FacilityMap.Passage? ChoosePassage(float now, FacilityZone desiredZone, Intent intent)
    {
        var start = area!;
        routes.Clear();
        roomsToSearch.Clear();
        routes[start] = (null, 0);
        roomsToSearch.Enqueue(start);
        bool civilian = Player.Role is RoleTypeId.ClassD or RoleTypeId.Scientist;
        bool needsGate = civilian && !Carries(DoorPermissionFlags.ExitGates);
        bool needsCheckpoint = civilian && !Carries(DoorPermissionFlags.Checkpoints);
        bool wantsGun = civilian && seeksWeapon && FindGun() == null;
        bool needsPass = !evacuating && (start.Room.Zone == FacilityZone.LightContainment && needsCheckpoint ||
            start.Room.Zone == FacilityZone.Entrance && needsGate);
        FacilityMap.Passage? best = null;
        float highest = float.NegativeInfinity;
        bool bestIsQuickReturn = false;
        int bestEvacuationRank = -1;
        var journal = Journal;
        journal?.BeginRoute();
        while (roomsToSearch.Count > 0)
        {
            var room = roomsToSearch.Dequeue();
            var route = routes[room];
            foreach (var exit in room.Exits)
            {
                if (!KnowsEntrance(exit) || float.IsPositiveInfinity(Passable(exit))) continue;
                if (civilian && intent == Intent.Escape && desiredZone != FacilityZone.LightContainment &&
                    exit.Lift != null && LeadsToZone(room.Room.Name, FacilityZone.LightContainment)) continue;
                var first = route.First ?? exit;
                bool familiar = KnowsPassage(exit);
                float score = travelled.Contains(exit) ? -6f : 11f + 4f * profile.Curiosity;
                int rank = 0;
                if (familiar)
                {
                    var next = exit.To;
                    if (routes.ContainsKey(next)) continue;
                    bool same = next.Room.Zone == start.Room.Zone;
                    bool desired = next.Room.Zone == desiredZone;
                    if (evacuating && !same && !desired) continue;
                    if (same)
                    {
                        routes[next] = (first, route.Steps + 1);
                        roomsToSearch.Enqueue(next);
                    }
                    if (civilian && intent == Intent.Escape && same && desiredZone != FacilityZone.LightContainment &&
                        visited.ContainsKey(next) && LeadsToZone(next.Room.Name, FacilityZone.LightContainment))
                        continue;
                    if (room == start && room.Room.Name == RoomName.HczCheckpointToEntranceZone &&
                        (checkpointDestination == next.Room.Zone || desired) &&
                        next.Room.Name != room.Room.Name && room.Room.Zone == next.Room.Zone)
                        score += 60f;
                    if (!evacuating && visited.TryGetValue(next, out float last))
                    {
                        float absence = now - last;
                        score += Mathf.Clamp(absence / 8f - 3f, -3f, 5f);
                        if (first.Lift != null && first.To.Room == first.From.Room && absence < 65f) score -= 45f;
                        if (sawComputer && (knownGenerators.Contains(next) || next.Room.Name == RoomName.Hcz079) && absence > 15f) score += 16f;
                        if (absence > 18f && (needsCheckpoint && likesRefining && cards.Count > 0 && next == observed914 ||
                            needsGate && next.Room.Name == RoomName.Hcz096 ||
                            wantsGun && next.Room.Name is RoomName.LczArmory or RoomName.HczArmory))
                            score += 10f;
                    }
                    if (room == start || !travelled.Contains(exit)) score += InterestIn(exit, now);
                    if (start.Room.Zone != desiredZone && desired && (!needsPass || room == start))
                        score += evacuating ? 95f : 65f;
                    if (start.Room.Zone != desiredZone && same && LeadsToZone(next.Room.Name, desiredZone))
                        score += evacuating ? 50f : needsPass ? visited.ContainsKey(next) ? -15f : 0f :
                            intent == Intent.Escape ? 37f + profile.Intelligence * 9f : 25f;
                    if (start.Room.Zone == desiredZone && !same) score -= 45f;
                    if (Soldier && intent == Intent.Patrol && desiredZone == FacilityZone.HeavyContainment &&
                        now >= waveUntil && next.Room.Name is RoomName.EzGateA or RoomName.EzGateB)
                        score -= 20f * (1f - .35f * profile.Curiosity);
                    if (!evacuating && Soldier && !returnToPanel && room.Room.Zone != FacilityZone.Surface &&
                        next.Room.Zone == FacilityZone.Surface) score -= 55f;
                    if (civilian && room.Room.Zone == FacilityZone.HeavyContainment && next.Room.Zone == FacilityZone.LightContainment)
                        score -= 22f;
                    if (evacuating) rank = desired ? 3 : LeadsToZone(next.Room.Name, desiredZone) ? 2 : !visited.ContainsKey(next) ? 1 : 0;
                }
                else
                {
                    bool sign = LeadsToZone(room.Room.Name, desiredZone);
                    if (exit.Lift != null && room.Room.Zone == FacilityZone.Surface && !surfaceLandings.Contains(exit)) continue;
                    if (sign && room.Room.Name == RoomName.HczCheckpointToEntranceZone)
                        score += room == start && checkpointDestination == start.Room.Zone ? 42f : 27f;
                    if (sign && exit.Lift != null)
                        score += needsPass && room != start ? -30f : start.Room.Zone != desiredZone ? 27f : -8f;
                    if (evacuating) rank = sign ? exit.Lift != null ? 3 : 2 : 1;
                }
                if (exit.Lift != null && room.Room.Name is RoomName.HczWarhead or RoomName.Hcz049 &&
                    !evacuating && intent == Intent.Patrol && (room.Room.Name != RoomName.HczWarhead || !willArmWarhead || sawLever))
                    score -= 10f;
                if (room == start && exit.Lift != null && room.Room.Name == RoomName.HczWarhead &&
                    !evacuating && willArmWarhead && !sawLever && !returnToPanel && LocalTrail() == RoomTrails.SiloEntrance)
                    score += 12f + 9f * profile.Curiosity;
                if (intent == Intent.Patrol && room == start && room.Room.Zone == FacilityZone.Surface && exit.Lift != null &&
                    IsAssignedGate(exit)) score += 42f;
                if (IsRecentReverse(first, now)) score -= 25f;
                score += profile.Range(0, 5f) - route.Steps * 1.65f - DoorLoopCost(first, now, intent);
                if (room == start)
                    score -= Mathf.Min(14f, Vector3.Distance(Player.Position, exit.Entrance) * .16f);
                bool quickReturn = !evacuating && first.Lift == null && now - lastPassageAt < 4f && IsRecentReverse(first, now);
                journal?.Offer(first, exit.To.Index, familiar, route.Steps + 1, score, rank, quickReturn);
                if (best == null || rank > bestEvacuationRank || rank == bestEvacuationRank &&
                    (bestIsQuickReturn && !quickReturn || bestIsQuickReturn == quickReturn && score > highest))
                    (best, highest, bestIsQuickReturn, bestEvacuationRank) = (first, score, quickReturn, rank);
            }
        }
        journal?.Route(now, start, best, intent, desiredZone, needsCheckpoint, needsGate, wantsGun);
        return best;
    }

    private static bool LeadsToZone(RoomName sign, FacilityZone zone) => zone switch
    {
        FacilityZone.HeavyContainment => sign is RoomName.LczCheckpointA or RoomName.LczCheckpointB or RoomName.HczCheckpointToEntranceZone,
        FacilityZone.LightContainment => sign is RoomName.HczCheckpointA or RoomName.HczCheckpointB,
        FacilityZone.Entrance => sign == RoomName.HczCheckpointToEntranceZone,
        FacilityZone.Surface => sign is RoomName.EzGateA or RoomName.EzGateB,
        _ => false
    };
}

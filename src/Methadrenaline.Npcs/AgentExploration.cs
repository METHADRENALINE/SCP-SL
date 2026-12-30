using System.Collections.Generic;
using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using MapGeneration;
using Methadrenaline.Server;
using PlayerRoles;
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
        cardGoal = ambition < .48 ? CardGoal.Checkpoint : ambition < .85 ? CardGoal.Gate : CardGoal.O5;
        candyRoom = null;
        nextCandyVisit = inspectCandyUntil = 0;
        inspectLanding = null;
        inspectLandingUntil = 0;
        searchCorner = null;
        surfaceUntil = surfaceScan = nextEscapeScan = 0;
        surfaceStep = null;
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
        willArmWarhead = random.NextDouble() < .07f + .24f * profile.Boldness + .1f * profile.Curiosity;
        fightsRivalCivilians = random.NextDouble() < .15f + .52f * profile.Boldness - .18f * profile.SelfPreservation;
    }

    private void EnterRoom(FacilityMap.Area? previous, FacilityMap.Area here, float now)
    {
        Journal?.Enter(here, previous);
        visited[here] = now;
        scanUntil = now + profile.Range(1.1f, 2.15f);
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
                    if (back.To == previous && (used.Lift != null ? used.Lift == back.Lift : used.Door == back.Door))
                        travelled.Add(back);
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
        if (!seeksWeapon || !Carries(DoorPermissionFlags.ArmoryLevelOne) || FindGun() != null ||
            area == null || evacuating || now < threatenUntil) return false;
        if (armoryDetour != null && (now >= armoryUntil || armoryDetour.Room.Zone != area.Room.Zone))
            armoryDetour = null;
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
        if (area == null || Player.IsDisarmed) return false;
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
            RoomName.Hcz127 or RoomName.HczMicroHID => seeksWeapon,
            RoomName.HczArmory or RoomName.LczArmory => seeksWeapon && FindGun() == null,
            RoomName.HczWarhead => willArmWarhead && !sawLever,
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
        if (now < scanUntil && !evacuating && !approachLocked && !crossing &&
            (travel == null || IsRecentReverse(travel, now)) && area.Room.Shape != RoomShape.Endroom)
        {
            travel = null;
            LookAround(now);
            return true;
        }
        if (travel == null) return false;
        return FollowPassage(travel, now, intent, run);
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
                var first = route.First ?? exit;
                bool familiar = KnowsPassage(exit);
                float score = travelled.Contains(exit) ? -6f : 7f;
                int rank = 0;
                if (familiar)
                {
                    var next = exit.To;
                    if (routes.ContainsKey(next)) continue;
                    bool same = next.Room.Zone == start.Room.Zone;
                    bool desired = next.Room.Zone == desiredZone;
                    if (evacuating && !same && !desired) continue;
                    if (!evacuating || same)
                    {
                        routes[next] = (first, route.Steps + 1);
                        roomsToSearch.Enqueue(next);
                    }
                    if (room == start && room.Room.Name == RoomName.HczCheckpointToEntranceZone &&
                        (checkpointDestination == next.Room.Zone || desired) &&
                        next.Room.Name != room.Room.Name && room.Room.Zone == next.Room.Zone)
                        score += 60f;
                    if (!evacuating && visited.TryGetValue(next, out float last))
                    {
                        float absence = now - last;
                        score += Mathf.Clamp(absence / 12f, 0f, 5f);
                        if (first.Lift != null && first.To.Room == first.From.Room && absence < 65f) score -= 45f;
                        if (sawComputer && (knownGenerators.Contains(next) || next.Room.Name == RoomName.Hcz079) && absence > 15f) score += 16f;
                        if (absence > 18f && (needsCheckpoint && likesRefining && cards.Count > 0 && next == observed914 ||
                            needsGate && next.Room.Name == RoomName.Hcz096 ||
                            wantsGun && next.Room.Name is RoomName.LczArmory or RoomName.HczArmory))
                            score += 10f;
                    }
                    if (room == start || !travelled.Contains(exit)) score += InterestIn(exit, now);
                    if (start.Room.Zone != desiredZone && desired && room.Room.Zone != desiredZone)
                        score += evacuating ? 95f : 65f;
                    if (start.Room.Zone != desiredZone && same && LeadsToZone(next.Room.Name, desiredZone))
                        score += evacuating ? 32f : 18f;
                    if (start.Room.Zone == desiredZone && !same) score -= 45f;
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
                    if (sign && (exit.Lift != null || room.Room.Name == RoomName.HczCheckpointToEntranceZone))
                        score += start.Room.Zone != desiredZone ? 27f : -8f;
                    if (evacuating) rank = sign ? 2 : 1;
                }
                if (exit.Lift != null && room.Room.Name is RoomName.HczWarhead or RoomName.Hcz049 &&
                    !evacuating && intent == Intent.Patrol && (room.Room.Name != RoomName.HczWarhead || !willArmWarhead || sawLever))
                    score -= 10f;
                if (intent == Intent.Patrol && room == start && room.Room.Zone == FacilityZone.Surface && exit.Lift != null &&
                    IsAssignedGate(exit)) score += 42f;
                if (IsRecentReverse(first, now)) score -= 25f;
                score += profile.Range(0, 5f) - route.Steps * 3f - DoorLoopCost(first, now, intent);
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

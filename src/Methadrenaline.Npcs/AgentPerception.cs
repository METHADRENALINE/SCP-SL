using System.Collections.Generic;
using CustomPlayerEffects;
using Interactables.Interobjects.DoorUtils;
using InventorySystem.Items;
using LabApi.Features.Wrappers;
using MapGeneration;
using Methadrenaline.Server;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps.Scp106;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly HashSet<FacilityMap.Passage> noticed = new();
    private readonly HashSet<FacilityMap.Passage> identified = new();
    private readonly Dictionary<FacilityMap.Area, float> recognized = new();
    private readonly Dictionary<FacilityMap.Area, float> preferences = new();
    private enum Supply { Access, Weapon, Medicine }
    private readonly Dictionary<(FacilityMap.Area Room, Supply Kind), SupplySighting> sightings = new();
    private Supply recalledKind;
    private readonly HashSet<(RoomName, Supply)> finds = new();
    private float lastShy, lastCry, lastLift, nextRecallSupply, supplyUntil, partnerUntil, lastPartnerMove;
    private Vector3 partnerPosition;
    private FacilityMap.Area? recalledRoom;
    private readonly List<Vector3> visibleGroup = new();
    private int groupFrame = -1;
    private int sightFrame = -1;
    private float sight, nextThreshold, checkSupplyUntil;
    private readonly struct SupplySighting(ItemType type, Vector3 position, float time)
    {
        internal readonly ItemType Type = type;
        internal readonly Vector3 Point = position;
        internal readonly float Seen = time;
    }

    private void ResetPerception()
    {
        ResetAwareness();
        sightFrame = groupFrame = -1;
        nextThreshold = checkSupplyUntil = 0;
        lastShy = lastLift = lastCry = float.NegativeInfinity;
        recalledRoom = null;
        partnerUntil = lastPartnerMove = nextRecallSupply = supplyUntil = 0;
    }

    internal void ResetRoundKnowledge()
    {
        ResetTrust();
        ResetDogKnowledge();
        System.Array.Clear(footsteps, 0, footsteps.Length);
        visited.Clear();
        travelled.Clear();
        learnedZones.Clear();
        surfaceVisits.Clear();
        streetOptions.Clear();
        surfaceLandings.Clear();
        outdoorDoors.Clear();
        knownEvacuation = null;
        knownGenerators.Clear();
        seenGenerators.Clear();
        lastSweep.Clear();
        sawComputer = learnedReprisals = false;
        observed914 = null;
        noticed.Clear();
        identified.Clear();
        recognized.Clear();
        preferences.Clear();
        sightings.Clear();
        finds.Clear();
    }

    private void ForgetRoom(FacilityMap.Area room)
    {
        Journal?.Emit("npc.forgot", new { area = room.Index });
        recognized.Remove(room);
        sightings.Remove((room, Supply.Access));
        sightings.Remove((room, Supply.Weapon));
        sightings.Remove((room, Supply.Medicine));
        if (recalledRoom == room) recalledRoom = null;
        noticed.RemoveWhere(e => e.From == room);
        identified.RemoveWhere(e => e.From == room || e.To == room);
    }

    internal bool KnowsRoom(FacilityMap.Area room) => room == area || visited.ContainsKey(room) ||
        recognized.ContainsKey(room) || learnedZones.Contains(room.Room.Zone);

    private bool KnowsEntrance(FacilityMap.Passage edge) => noticed.Contains(edge) || KnowsPassage(edge);

    private static bool Submerged(Player target)
    {
        if (target.RoleBase is not Scp106Role role) return false;
        var sink = role.Sinkhole;
        return PerceptionRules.Hidden106(role.IsStalking, sink?.TargetSubmerged == true, sink?.IsHidden == true,
            sink?.SubmergeProgress ?? 0f);
    }

    internal bool CanSeeTarget(Player target)
    {
        if (target == Player || target.IsDestroyed || !target.IsAlive || target.Role == RoleTypeId.Scp079) return false;
        var camera = Player.Camera;
        return CanNotice(target, camera.position, camera.forward, SightRange());
    }

    internal bool CanInspect(Vector3 point, float range)
    {
        var eye = Player.Camera;
        Vector3 offset = point - eye.position;
        range = Mathf.Min(range, SightRange());
        return offset.sqrMagnitude <= range * range && Vector3.Dot(eye.forward, offset.normalized) >= .35f &&
            ClearLine(eye.position, point);
    }

    private static bool InView(Vector3 delta, Vector3 forward, float range) =>
        range > 0 && delta.sqrMagnitude <= range * range && Vector3.Dot(delta.normalized, forward) >= .41f;

    internal void InspectScpBody(RoleTypeId role, Vector3 point, double createdAt)
    {
        if (role == RoleTypeId.Scp096 ? !Cries.CanLearnFromBody(createdAt) : DogTerminated || createdAt <= lastDogSighting)
            return;
        if (Player.IsDestroyed || !Player.IsAlive || !Player.IsHuman) return;
        var eye = Player.Camera;
        if (InView(point - eye.position, eye.forward, SightRange()) && SightLine(eye.position, point))
            SawScpDeath(role, point, true);
    }

    private bool CanNotice(Player other, Vector3 eye, Vector3 forward, float range)
    {
        Vector3 delta = AimPoint(other) - eye;
        if (!InView(delta, forward, range) || Submerged(other) || other.GetEffect<Invisible>()?.IsEnabled == true || !SightLine(eye, eye + delta)) return false;
        return Player.RoleBase is not FpcStandardRoleBase viewer || viewer.VisibilityController == null ||
            viewer.VisibilityController.ValidateVisibility(other.ReferenceHub);
    }

    private float SightRange()
    {
        if (Time.frameCount == sightFrame) return sight;
        sightFrame = Time.frameCount;
        if (Player.GetEffect<Flashed>()?.IsEnabled == true) return sight = 0;
        if (RoundParticipants.Mode == "hideandseek" && RoundParticipants.HuntStarted)
            return sight = RoundParticipants.IsHunter(Player) ? 18 : 28;
        if (Player.IsHuman && Player.GetEffect<Scp1344>()?.IsEnabled == true) return sight = 43;
        if (Player.IsHuman && (RoundParticipants.BlackoutActive || area != null &&
            RoomLightController.IsInDarkenedRoom(area.Room, Player.Position)))
            return sight = Player.CurrentItem?.Base is InventorySystem.Items.ToggleableLights.ToggleableLightItemBase
                { IsEmittingLight: true } ? 24 : 9;
        return sight = Player.Role == RoleTypeId.Scp939 ? 18 : Player.IsHuman ? 43 : 36;
    }

    private float Crowding(Vector3 point)
    {
        if (groupFrame != Time.frameCount)
        {
            groupFrame = Time.frameCount;
            visibleGroup.Clear();
            foreach (var other in Service.Scene)
            {
                if (other == Player || other.IsDestroyed || !other.IsAlive || other.Role == RoleTypeId.Scp079 ||
                    (other.Position - Player.Position).sqrMagnitude > 400f || ApparentRole(Player, other).GetTeam() != Player.Team ||
                    !CanSeeTarget(other)) continue;
                visibleGroup.Add(other.Position);
            }
        }
        int count = 0;
        foreach (var member in visibleGroup)
            if ((point - member).sqrMagnitude < 9f) count++;
        return count;
    }

    private float PursuitConfidence(float now) =>
        PerceptionRules.Pursuit(now - lastShy, now - lastCry, now - lastLift, profile.Intelligence);

    private void RegisterLiftSignal(float now) => lastLift = now;

    private void InspectApproach(float now)
    {
        if (now < nextThreshold || crossing || ridingLift || !walking || area == null ||
            passage is not { Lift: null } edge || edge.From != area || KnowsPassage(edge)) return;
        nextThreshold = now + .095f;
        if (Flat(Player.Position - edge.Entrance).sqrMagnitude <= 9f) InspectThresholds(now, edge);
    }

    private bool SeesDoorway(DoorVariant? door, Vector3 position)
    {
        var eye = Player.Camera;
        var center = position + Vector3.up * 1.28f;
        if (Visible(center)) return true;
        if (door == null || (center - eye.position).sqrMagnitude > 144f) return false;
        Vector3 side = door.transform.right * .58f;
        return Visible(center - side) || Visible(center + side) || Visible(position + Vector3.up * .48f);

        bool Visible(Vector3 point)
        {
            if (!InView(point - eye.position)) return false;
            if (!Physics.Linecast(eye.position, point, out var hit, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore))
                return true;
            return door != null && hit.collider.GetComponentInParent<DoorVariant>() == door;
        }
    }

    private void InspectThresholds(float now, FacilityMap.Passage? approach = null)
    {
        if (area == null || ridingLift || area.Room.Name == RoomName.Pocket || SightRange() <= 0) return;
        var eye = Player.Camera;
        foreach (var edge in area.Exits)
        {
            if (approach != null && edge != approach || KnowsPassage(edge)) continue;
            var offset = edge.Entrance - Player.Position;
            float square = Flat(offset).sqrMagnitude;
            if (square > 9f && noticed.Contains(edge) || offset.sqrMagnitude > 26f * 26f) continue;
            if (!SeesDoorway(edge.Door, edge.Entrance) &&
                !CanInspect(edge.Across(-.38f) + Vector3.up * 1.36f, 27)) continue;
            if (noticed.Add(edge) && travel != null && travel != edge && !approachLocked && !crossing &&
                IsRecentReverse(travel, now) && !IsRecentReverse(edge, now))
                travel = null;
            if (edge.Lift != null)
            {
                if (area.Room.Zone == FacilityZone.Surface) surfaceLandings.Add(edge);
                continue;
            }
            if (square > 9f || Mathf.Abs(offset.y) >= 2.3f) continue;
            float facing = Vector3.Dot(eye.forward, (edge.Entrance + Vector3.up * 1.36f - eye.position).normalized);
            var door = edge.Door;
            bool open = door == null || DoorIsBroken(door) || door.GetExactState() >= .78f;
            bool glass = false;
            bool signed = false;
            if (!open && edge.Sign is { } sign && sign)
            {
                var point = sign.position;
                signed = CanInspect(point + (eye.position - point).normalized * .24f, 5f);
            }
            if (open || area.Room.Zone == FacilityZone.Entrance)
            {
                var beyond = edge.Across(.8f) + Vector3.up * 1.36f;
                bool blocked = Physics.Linecast(eye.position, beyond, out var hit, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore);
                glass = area.Room.Zone == FacilityZone.Entrance && edge.To.Room.Zone == FacilityZone.Entrance &&
                    (!blocked || hit.collider.GetComponentInParent<BreakableWindow>() != null ||
                    door != null && hit.collider.GetComponentInParent<DoorVariant>() == door &&
                    door.name.StartsWith("EZ BreakableDoor", System.StringComparison.OrdinalIgnoreCase));
                open &= !blocked;
            }
            if (!PerceptionRules.RecognizesRoom(square, offset.y, facing, true, open, glass, signed)) continue;
            identified.Add(edge);
            recognized[edge.To] = now;
            Journal?.Emit("npc.recognized", new
            {
                from = area.Index, to = edge.To.Index, room = edge.To.Room.Name.ToString(), shape = edge.To.Room.Shape.ToString(),
                facing, open, glass, signed, meters = Mathf.Sqrt(square)
            }, edge.Entrance);
            if (edge.To.Room.Name == RoomName.Lcz914) observed914 = edge.To;
            foreach (var back in edge.To.Exits)
                if (back.To == area && back.Door == door && back.Opening == edge.Opening) identified.Add(back);
            bool gate = edge.To.Room.Name is RoomName.EzGateA or RoomName.EzGateB;
            bool bypassGate = gate && Soldier && Intent == Intent.Patrol && travelZone == FacilityZone.HeavyContainment &&
                !returnToPanel && now >= waveUntil && random.NextDouble() > .22f * profile.Curiosity;
            if (edge != passage || crossing || evacuating || departure != null || visibleEnemy != null || now < forgetAt ||
                Intent is not (Intent.Search or Intent.Explore or Intent.Patrol or Intent.Escape) ||
                edge.To.Room.Shape != RoomShape.Endroom || edge.To.Room.Zone != area.Room.Zone ||
                LeadsToZone(edge.To.Room.Name, travelZone) || gate && !bypassGate ||
                Vector3.Dot(Flat(offset), (edge.Across(1f) - edge.Entrance).normalized) < .9f ||
                InterestIn(edge, now) >= -2f) continue;
            foreach (var alternative in area.Exits)
            {
                if (alternative == edge || !KnowsEntrance(alternative) || !bypassGate && IsRecentReverse(alternative, now) ||
                    float.IsPositiveInfinity(Passable(alternative))) continue;
                avoid[edge] = now + profile.Range(8f, 22f);
                Journal?.Emit("npc.skip", new { reason = "dead_end", from = area.Index, to = edge.To.Index, seconds = avoid[edge] - now }, edge.Entrance);
                travel = null;
                approachLocked = false;
                wanderAt = 0;
                walking = false;
                Goal = null;
                NextDecision = Mathf.Min(NextDecision, now);
                RefreshRoute();
                break;
            }
        }
    }

    private float InterestIn(FacilityMap.Passage edge, float now)
    {
        if (!KnowsPassage(edge) || edge.Lift != null || evacuating) return 0f;
        var room = edge.To;
        if (!preferences.TryGetValue(room, out float roll)) preferences[room] = roll = profile.Range(0f, 1f);
        bool deadEnd = room.Room.Shape == RoomShape.Endroom;
        if (!Player.IsHuman) return deadEnd ? profile.Curiosity * 5f - 6f * roll : 0f;
        bool checkpoint = !Carries(DoorPermissionFlags.Checkpoints);
        bool gate = !Carries(DoorPermissionFlags.ExitGates);
        var name = room.Room.Name;
        bool interestedInMicro = name == RoomName.HczMicroHID && WantsSupply(ItemType.MicroHID);
        bool interestedIn127 = name == RoomName.Hcz127 && WantsSupply(ItemType.GunSCP127);
        bool gun = interestedInMicro || interestedIn127 || seeksWeapon && FindGun() == null;
        bool heal = Player.Health < Player.MaxHealth * .7f;
        float chance = name switch
        {
            RoomName.Lcz914 when likesRefining && cards.Count > 0 && (checkpoint || gate) => .94f,
            RoomName.Lcz330 when checkpoint || gun => .73f,
            RoomName.Lcz173 when checkpoint || gun || heal => .36f + .28f * profile.Curiosity,
            RoomName.HczServers when gate || heal => .24f + .2f * profile.Curiosity,
            RoomName.Hcz096 when gate && Carries(DoorPermissionFlags.ContainmentLevelTwo) => .9f,
            RoomName.LczArmory or RoomName.HczArmory when gun && Carries(DoorPermissionFlags.ArmoryLevelOne) => .92f,
            RoomName.HczMicroHID when interestedInMicro => .48f + .24f * profile.Boldness +
                (Carries(DoorPermissionFlags.ArmoryLevelThree) ? .22f : 0f),
            RoomName.Hcz127 when interestedIn127 => .42f + .29f * profile.Curiosity +
                (Carries(DoorPermissionFlags.ContainmentLevelThree) ? .22f : 0f),
            RoomName.HczMicroHID when gate => .32f + .21f * profile.Curiosity,
            RoomName.HczWarhead when willArmWarhead && !sawLever => .83f,
            RoomName.LczComputerRoom or RoomName.LczToilets or RoomName.LczGlassroom or RoomName.LczGreenhouse
                when checkpoint || heal => .58f,
            RoomName.EzOfficeLarge or RoomName.EzOfficeSmall or RoomName.EzOfficeStoried or RoomName.EzRedroom
                when gun || gate || heal => .41f,
            _ => 0f
        };
        bool searched = lastSweep.TryGetValue(room, out float swept) && now - swept < 48f;
        if (gate || checkpoint) Assess(Supply.Access);
        if (gun) Assess(Supply.Weapon);
        if (heal) Assess(Supply.Medicine);

        void Assess(Supply kind)
        {
            if (sightings.TryGetValue((room, kind), out var item) && now - item.Seen < 65f && WantsSupply(item.Type))
            {
                chance = Mathf.Max(chance, .95f - (now - item.Seen) * .007f);
                searched = false;
            }
            else if (finds.Contains((name, kind)))
                chance = Mathf.Min(.92f, chance + .16f * profile.Intelligence);
        }
        if (!deadEnd && chance == 0) return 0;
        return PerceptionRules.RoomInterest(deadEnd, chance, profile.Curiosity, profile.Intelligence, roll, searched);
    }

    private bool WantsSupply(ItemType type) => type switch
    {
        ItemType.MicroHID => WantsSpecialWeapon(type) && !HasUsableItem(type),
        ItemType.GunSCP127 => !HasUsableItem(type) &&
            (seeksWeapon || FindGun() == null || Preference(type) > .55f - .3f * profile.Curiosity),
        ItemType.Medkit or ItemType.Painkillers or ItemType.SCP500 or ItemType.Adrenaline => Player.Health < Player.MaxHealth * .68f,
        ItemType.KeycardZoneManager => !Carries(DoorPermissionFlags.Checkpoints),
        ItemType.KeycardMTFCaptain or ItemType.KeycardMTFOperative or ItemType.KeycardChaosInsurgency or
        ItemType.KeycardO5 or ItemType.KeycardFacilityManager or ItemType.SurfaceAccessPass =>
            !Carries(DoorPermissionFlags.ExitGates),
        _ => seeksWeapon && UsefulLoot.Category(type) is ItemCategory.Firearm or ItemCategory.SpecialWeapon && FindGun() == null
    };

    private void RememberLoot(Pickup pickup, float now)
    {
        if (area == null || pickup.Type == ItemType.Coin || RoundParticipants.IsSiteMap(pickup.Type, pickup.Serial)) return;
        Supply kind;
        if (UsefulLoot.IsCard(pickup.Type)) kind = Supply.Access;
        else if (pickup.Type is ItemType.Medkit or ItemType.Painkillers or ItemType.SCP500 or ItemType.Adrenaline) kind = Supply.Medicine;
        else if (UsefulLoot.Category(pickup.Type) is ItemCategory.Firearm or ItemCategory.SpecialWeapon) kind = Supply.Weapon;
        else return;
        finds.Add((area.Room.Name, kind));
        var key = (area, kind);
        if (sightings.TryGetValue(key, out var previous) && previous.Type != pickup.Type &&
            now - previous.Seen < 12f && WantsSupply(previous.Type) && !WantsSupply(pickup.Type)) return;
        Journal?.Supply(pickup, kind);
        sightings[key] = new SupplySighting(pickup.Type, pickup.Position, now);
    }

    private void ForgetSupply(Vector3 point)
    {
        if (area == null) return;
        for (var kind = Supply.Access; kind <= Supply.Medicine; kind++)
        {
            var key = (area, kind);
            if (sightings.TryGetValue(key, out var item) && (item.Point - point).sqrMagnitude < .04f)
                sightings.Remove(key);
        }
    }

    private bool TryRecallSupply(float now)
    {
        if (area == null || visibleEnemy != null || now < threatenUntil || evacuating || Player.IsDisarmed ||
            now < forgetAt && !(stepMemory && recalledRoom != null) || approachLocked ||
            area.Room.Zone == FacilityZone.Surface) return false;
        if (recalledRoom != null && (now > supplyUntil || recalledRoom.Room.Zone != area.Room.Zone ||
            !sightings.TryGetValue((recalledRoom, recalledKind), out var item) || !WantsSupply(item.Type))) recalledRoom = null;
        if (recalledRoom == null)
        {
            if (now < nextRecallSupply || supplies != null || storage != null) return false;
            nextRecallSupply = now + profile.Range(3f, 6f);
            float best = .25f;
            foreach (var pair in sightings)
            {
                var seen = pair.Value;
                if (pair.Key.Room == area || pair.Key.Room.Room.Zone != area.Room.Zone || now - seen.Seen > 65f ||
                    !WantsSupply(seen.Type) || !visited.ContainsKey(pair.Key.Room)) continue;
                float score = profile.Intelligence + profile.Range(0f, .55f) -
                    (now - seen.Seen) / 95f - Vector3.Distance(Player.Position, seen.Point) / 110f;
                if (score <= best) continue;
                (recalledRoom, recalledKind) = pair.Key;
                best = score;
            }
            if (recalledRoom == null) return false;
            nextRecallSupply = now + 22f;
            supplyUntil = now + 16f;
            checkSupplyUntil = 0;
        }
        if (area == recalledRoom)
        {
            var point = sightings[(area, recalledKind)].Point;
            if (!CanInspect(point + Vector3.up * .1f, 12f))
            {
                if (!RecentlyFailed(point, now) && (Player.Position - point).sqrMagnitude > 3f)
                { Set(Intent.Search, point, aim: point); return true; }
                if (checkSupplyUntil == 0) checkSupplyUntil = now + .85f;
                if (now < checkSupplyUntil)
                { Set(Intent.Search, null, aim: point); return true; }
                recalledRoom = null;
                return false;
            }
            sightings.Remove((area, recalledKind));
            recalledRoom = null;
            nextLootScan = 0;
            return TryLoot(now, false);
        }
        var step = Service.Map.Route(area, recalledRoom, RoutingCost);
        if (step != null && !(IsRecentReverse(step, now) && recentDoors.RepeatCost(step, now) > 14f))
            return FollowPassage(step, now, Intent.Loot, false);
        recalledRoom = null;
        return false;
    }
}

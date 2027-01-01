using System;
using System.Collections.Generic;
using System.Linq;
using CustomPlayerEffects;
using LabApi.Features.Wrappers;
using MapGeneration;
using Interactables.Interobjects.DoorUtils;
using Methadrenaline.Server;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps.Scp049.Zombies;
using PlayerRoles.PlayableScps.Scp939;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal enum Intent { Wait, Explore, Search, Escape, Loot, Fight, Retreat, Escort, Follow, Ambush, Hide, Support, Objective, Patrol }

internal sealed partial class Agent
{
    internal readonly Player Player;
    internal readonly int UnitNumber;
    internal readonly NpcService Service;
    private readonly MotionProfile profile;
    internal readonly CryMemory Cries;
    private Vector3 cryOrigin;
    private readonly bool prefersDetention;
    private readonly FacilityZone patrolZone;
    private float cuffAfter, cuffRefusedUntil;
    private readonly System.Random random;
    private readonly Dictionary<FacilityMap.Area, float> visited = new();
    private Pickup? supplies;
    private LockerChamber? storage;
    private FacilityMap.Area? area;
    private Player? visibleEnemy, partner;
    private FacilityMap.Passage? departure;
    private float leaveAfter, departureUntil, dodgeUntil;
    private Vector3 friendlyShot, shotBearing;
    private float alertUntil, nextShotCue, nextStrafe, strafeSide;
    private bool Soldier => Player.Team is Team.FoundationForces or Team.ChaosInsurgency;
    internal int RoomsCrossed { get; private set; }
    private Vector3 memory, lastObservation;
    private bool stepMemory;
    private float escapeCommitUntil, listenAgainAt;
    private float focusUntil;
    private Player? focusedEnemy;
    private Vector3? hideout;
    private float forgetAt, observationStart, nextHear, threatenUntil, wanderAt, nextSupport, lastProgress, nextPerk;
    private Vector3? towerStart;
    private float climbUntil;
    private bool triedClimbing;
    private bool sprint, stealth, keepAim;
    private bool evacuating;
    private Vector3 steeringGoal, lookGoal;
    internal FpcMotor? Motor { get; private set; }
    internal Vector3 Input { get; private set; }
    internal float Yaw { get; private set; }
    private float pitch;
    internal float Pitch
    {
        get
        {
            if (!Cries.Careful) return pitch;
            bool fighting = visibleEnemy is { IsAlive: true } enemy && enemy.Role != RoleTypeId.Scp096 &&
                (Intent == Intent.Fight || TransitThreat || enemy.Role == RoleTypeId.Scp173);
            bool interacting = keepAim && !Goal.HasValue &&
                Intent is Intent.Loot or Intent.Objective && decision != nameof(TryScoutRoom) &&
                (lookGoal - Player.Camera.position).sqrMagnitude <= 9f;
            bool needsAim = panelLook.HasValue ? aimingAtControl : fighting || interacting || grenadePrimed;
            return Cries.LimitPitch(Time.realtimeSinceStartup, pitch, needsAim);
        }
        private set => pitch = value;
    }
    internal int Tickets = 10;
    internal float NextDecision;
    internal Intent Intent { get; private set; }
    internal Vector3? Goal { get; private set; }
    private string decision = "";

    internal Agent(NpcService service, Player player, int unitNumber, System.Random random)
    {
        Service = service;
        Player = player;
        UnitNumber = unitNumber;
        this.random = random;
        profile = new MotionProfile(random);
        Cries = new CryMemory(random, profile.Intelligence, profile.SelfPreservation, profile.Boldness);
        prefersDetention = random.NextDouble() < .55f + .3f * (profile.SelfPreservation - profile.Boldness);
        StealsRefinedCards = random.NextDouble() < .1f + .25f * profile.Boldness - .12f * profile.SelfPreservation;
        double patrol = random.NextDouble();
        patrolZone = patrol < .17f + .24f * profile.Curiosity + .14f * profile.Boldness ? FacilityZone.LightContainment :
            patrol < .9f - .2f * profile.SelfPreservation ? FacilityZone.HeavyContainment : FacilityZone.Entrance;
        RoleChanged();
    }

    internal void RoleChanged()
    {
        SoftReset();
        Cries.ResetLife();
        Yaw = Player.LookRotation.y;
        Pitch = Player.LookRotation.x;
        NextDecision = Time.realtimeSinceStartup + profile.Range(.2f, .8f);
    }

    internal void SoftReset()
    {
        traceState = null;
        if (Motor != null) NpcService.Motors.Remove(Motor);
        Motor = null;
        Input = Vector3.zero;
        ResetPerception();
        visibleEnemy = partner = null;
        alertUntil = nextShotCue = nextStrafe = 0;
        strafeSide = profile.Bias;
        supplies = null;
        storage = null;
        area = null;
        RoomsCrossed = 0;
        StartExploring();
        ResetReprisals();
        cuffAfter = cuffRefusedUntil = guardFlightUntil = 0;
        boundTo = null;
        openedBehind = null;
        strandsPrisoner = random.NextDouble() < .12;
        departure = null;
        leaveAfter = departureUntil = dodgeUntil = 0;
        hideout = Goal = towerStart = null;
        triedClimbing = false;
        climbUntil = nextPerk = 0;
        memory = lastObservation = default;
        stepMemory = false;
        escapeCommitUntil = listenAgainAt = 0;
        focusUntil = 0;
        focusedEnemy = null;
        microReadyUntil = nextMicroAmbush = 0;
        forgetAt = observationStart = nextHear = threatenUntil = wanderAt = nextSupport = lastProgress = 0;
        ResetRoute();
        evacuating = false;
        ResetActions();
        ResetFacilityMemory();
        profile.Reset();
        Intent = Intent.Wait;
        decision = "";
        sprint = stealth = keepAim = false;
    }

    internal static bool Enemies(Player self, Player other)
    {
        if (self == other || !other.IsAlive || other.IsHost || other.IsTutorial) return false;
        string mode = RoundParticipants.Mode;
        if (mode == "hideandseek") return RoundParticipants.IsHunter(self) != RoundParticipants.IsHunter(other);
        if (mode == "paravoz") return RoundParticipants.IsCarrier(self) != RoundParticipants.IsCarrier(other);
        if (mode == "escort") return self.IsSCP != other.IsSCP;
        if (RoundParticipants.IsCouncilAgent(self)) return true;
        return HitboxIdentity.IsEnemy(self.Role, ApparentRole(self, other));
    }

    private bool LooksLikeScp(Player? target) =>
        target != null && ApparentRole(Player, target).GetTeam() == Team.SCPs;

    private static RoleTypeId ApparentRole(Player observer, Player target)
    {
        if (observer.IsHuman && target.RoleBase is PlayerRoles.PlayableScps.Scp3114.Scp3114Role { Disguised: true } skeleton)
            return skeleton.CurIdentity.StolenRole;
        return target.Role;
    }

    internal static bool ClearLine(Vector3 from, Vector3 to) =>
        !Physics.Linecast(from, to, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore);

    private Vector3 AimPoint(Player player)
    {
        var point = Vector3.Lerp(player.Position, player.Camera.position, .64f);
        if (player.RoleBase is Scp939Role dog) return DogAimPoint(dog, player.Position, point);
        if (player.RoleBase is ZombieRole zombie &&
            zombie.SubroutineModule.TryGetSubroutine<ZombieConsumeAbility>(out var feeding) && feeding.IsInProgress)
            point.y -= .48f;
        return point;
    }

    private Vector3 DogAimPoint(Scp939Role dog, Vector3 position, Vector3 fallback)
    {
        var model = dog.FpcModule.CharacterModelInstance;
        if (model != null)
        {
            var eye = Player.Camera.position;
            Vector3? covered = null;
            for (int pass = 0; pass < 2; pass++)
            {
                var part = pass == 0 ? HitboxType.Body : HitboxType.Headshot;
                foreach (var hitbox in model.Hitboxes)
                {
                    if (hitbox == null || hitbox.HitboxType != part) continue;
                    foreach (var shape in hitbox.TargetColliders)
                    {
                        if (shape == null || !shape.enabled || !shape.gameObject.activeInHierarchy) continue;
                        var center = shape.bounds.center;
                        if ((center - position).sqrMagnitude > 6.25f) continue;
                        if (ClearLine(eye, center)) return center;
                        covered ??= center;
                    }
                }
            }
            if (covered.HasValue) return covered.Value;
        }
        return dog.SubroutineModule.TryGetSubroutine<Scp939FocusAbility>(out var focus)
            ? Vector3.Lerp(fallback, position - Vector3.up * .32f, focus.State) : fallback;
    }

    private void Observe(float now)
    {
        var eye = Player.Camera;
        float range = SightRange();
        if (Player.IsHuman && area != null && !ridingLift && !evacuating && !approachLocked && !crossing) ObserveStorage(now);
        if (!sawComputer && Player.IsHuman && Service.Computer?.RoleBase is PlayerRoles.PlayableScps.Scp079.Scp079Role computer &&
            computer.SubroutineModule.TryGetSubroutine<PlayerRoles.PlayableScps.Scp079.Cameras.Scp079CurrentCameraSync>(out var sync) &&
            sync.CurrentCamera is { } camera)
        {
            Vector3 delta = camera.CameraPosition - eye.position;
            if (delta.sqrMagnitude < range * range && Vector3.Dot(eye.forward, delta.normalized) > .4f &&
                ClearLine(eye.position, camera.CameraPosition - delta.normalized * .25f)) sawComputer = true;
        }
        Player? best = null;
        float bestScore = float.MaxValue;
        bool tracking = TrackingPrey(now);
        if (quarryWeight > 0 && !tracking)
        {
            focusedEnemy = null;
            focusUntil = quarryWeight = 0;
        }
        float rememberedDistance = tracking ? (preyCue - eye.position).sqrMagnitude : 0f;
        foreach (var other in Service.Scene)
        {
            if (other == Player || !other.IsAlive || other.Role == RoleTypeId.Scp079) continue;
            bool cardRevengeTarget = WantsCardRevenge(other);
            if (!cardRevengeTarget && Player.Team == Team.FoundationForces && other.Role == RoleTypeId.ClassD && other.IsDisarmed &&
                RoundParticipants.Mode is "plain" or "blackout" &&
                !RoundParticipants.IsCouncilAgent(Player)) continue;
            float distance = (other.Position - eye.position).sqrMagnitude;
            float score = other == focusedEnemy && now < focusUntil ? distance * (tracking ? quarryWeight : .45f) :
                other == visibleEnemy ? distance * .68f : distance;
            if (cardRevengeTarget) score *= .5f;
            if (distance > range * range) continue;
            if (Player.Role == RoleTypeId.Scp096 && distance <= 18f * 18f && ActiveBeam(other)) score *= .015f;
            if (tracking && other != focusedEnemy &&
                !PerceptionRules.PreferChallenger(score, rememberedDistance, now - lastPreyCue, quarryWeight)) continue;
            bool recognize = Player.IsHuman && other.Role == RoleTypeId.Scp096;
            if (recognize && Cries.Hunting) score *= .15f;
            bool candidate = score < bestScore && MayAttack(other);
            if ((!candidate && !recognize) || !CanNotice(other, eye.position, eye.forward, range)) continue;
            if (recognize) { lastShy = now; Cries.SawShy(); }
            if (!candidate) continue;
            best = other;
            bestScore = score;
        }

        if (best != null)
        {
            bool reacquired = tracking && best == focusedEnemy;
            if (CanHuntPrey)
                RememberPrey(best, now, reacquired);
            else
            {
                if (best != focusedEnemy)
                {
                    focusedEnemy = best;
                    focusUntil = now + .5f + .72f * profile.Intelligence + profile.Range(0f, .32f);
                }
                forgetAt = now + profile.Range(4.5f, 8.5f);
            }
            if (visibleEnemy != best)
                observationStart = now + profile.Reaction * (reacquired ? .2f : Soldier || LooksLikeScp(best) ? .35f : 1f);
            lastObservation = memory = best.Position;
            stepMemory = false;
        }
        else if (visibleEnemy != null)
        {
            memory = lastObservation;
        }
        visibleEnemy = best;
        Journal?.Contact(best, lastObservation, now, "vision");
        if (TransitThreat && Player.IsSCP) PrepareTransitAttack(now);
        if (best == null && Player.IsHuman && !evacuating && !ridingLift && !approachLocked && !crossing) CheckGoggles(now);
    }

    internal void HearCry(Vector3 point, float now)
    {
        float square = (Player.Position - point).sqrMagnitude;
        if (square > CryMemory.Radius * CryMemory.Radius) return;
        lastCry = now;
        float distance = Mathf.Sqrt(square);
        if (!Cries.Hear(now, distance)) return;
        float spread = Mathf.Min(4f, distance * .12f);
        cryOrigin = point + new Vector3(profile.Range(-spread, spread), 0, profile.Range(-spread, spread));
        NextDecision = Mathf.Min(NextDecision, now);
        if (visibleEnemy?.Role == RoleTypeId.Scp096) Cries.Confirm();
        Journal?.Emit("npc.cry", new { response = Cries.Response.ToString(), Cries.Remembered, Cries.PitchLimit, distance }, cryOrigin);
        if (Cries.Response == CryResponse.Alert)
        {
            HearAt(cryOrigin, "cry");
            if (visibleEnemy == null && now >= alertUntil)
            {
                alertCabin = null;
                shotBearing = cryOrigin;
                alertUntil = now + profile.Range(.55f, 1.25f);
            }
            return;
        }
        if (visibleEnemy?.Role == RoleTypeId.Scp096)
        {
            visibleEnemy = null;
            Journal?.Contact(null, default, now, "cry");
        }
        if (visibleEnemy == null)
        {
            keepAim = false;
            forgetAt = alertUntil = 0;
        }
    }

    internal void WitnessKill(Vector3 victim, Player attacker)
    {
        var eye = Player.Camera;
        var delta = victim - eye.position;
        float range = SightRange();
        if (delta.sqrMagnitude > range * range || Vector3.Dot(eye.forward, delta.normalized) < .41f ||
            !ClearLine(eye.position, victim) || !CanNotice(attacker, eye.position, eye.forward, range)) return;
        Cries.WitnessKill();
    }

    private bool Avoids096(Player other) =>
        (Cries.Careful || Cries.Response == CryResponse.Panic && Cries.Fleeing(Time.realtimeSinceStartup)) &&
        other.Role == RoleTypeId.Scp096;

    private Vector3 EstimateBearing(Vector3 point)
    {
        Vector3 offset = point - Player.Position;
        float range = offset.magnitude;
        bool muffled = range > 5f && !ClearLine(Player.Camera.position, point + Vector3.up * .5f);
        float spread = PerceptionRules.BearingError(range, profile.Intelligence, muffled);
        var estimate = point + new Vector3(profile.Range(-spread, spread), 0, profile.Range(-spread, spread));
        if (muffled) estimate.y = Player.Position.y;
        return estimate;
    }

    internal void Hear(Player source, Vector3 point, bool gunshot = false, string cue = "step")
    {
        if (source == Player || visibleEnemy != null || Submerged(source) || Player.Role is RoleTypeId.Scp079) return;
        float now = Time.realtimeSinceStartup;
        if (now < nextHear && (!gunshot || now < nextShotCue)) return;
        if (TrackingPrey(now))
        {
            if (now >= nextHear && (!CanSeeTarget(source) || MayAttack(source)))
                FollowPreySound(point, gunshot ? "gunshot" : cue, now);
            return;
        }
        if (!gunshot)
        {
            if (cue is "door" or "step" && now < listenAgainAt) return;
            if (now < forgetAt || now < alertUntil || (point - Player.Position).sqrMagnitude < 2.25f) return;
            if (cue is "door" or "step" && (now < descendingUntil ||
                Mathf.Abs(point.y - Player.Position.y) > 3.5f && !ClearLine(Player.Camera.position, point + Vector3.up))) return;
            if (random.NextDouble() > .21f + .43f * profile.Curiosity)
            {
                nextHear = now + .28f;
                return;
            }
        }
        if (CanSeeTarget(source) && !MayAttack(source)) return;
        if (gunshot && now >= nextShotCue)
        {
            var bearing = EstimateBearing(point);
            RememberShot(point, bearing + Vector3.up * .4f);
            alertUntil = now + profile.Range(.55f, 1.1f);
            nextShotCue = now + .28f;
            NextDecision = Mathf.Min(NextDecision, now + profile.Reaction * (Soldier ? .25f : .45f));
            bool remembered = now >= forgetAt - 3f;
            if (remembered) RememberSound(bearing, now);
            Journal?.Emit("npc.sound", new { cue = "gunshot", remembered, alert = alertUntil - now }, bearing);
            return;
        }
        HearAt(point, cue);
    }

    internal void HearAt(Vector3 point, string cue)
    {
        float now = Time.realtimeSinceStartup;
        if (now < nextHear || visibleEnemy != null) return;
        if (TrackingPrey(now))
        {
            FollowPreySound(point, cue, now);
            return;
        }
        if (now < forgetAt - 3) return;
        RememberSound(EstimateBearing(point), now, cue is "step" or "door");
        Journal?.Emit("npc.sound", new { cue, remembered = true, duration = forgetAt - now }, memory);
    }

    private void RememberSound(Vector3 bearing, float now, bool step = false)
    {
        stepMemory = step;
        nextHear = now + profile.Range(.38f, .7f);
        memory = bearing;
        forgetAt = now + profile.Range(2.5f, 4.5f);
    }

    internal void UnderFire(Player source)
    {
        if (source == Player) return;
        bool seen = CanSeeTarget(source);
        Journal?.Emit("npc.under_fire", new { seen }, target: seen ? source : null);
        if (seen && Player.IsHuman && !LooksLikeScp(source) && !Enemies(Player, source))
        {
            float time = Time.realtimeSinceStartup;
            if (source == hitAlly && time < hitAllyUntil) learnedReprisals = true;
            if (time >= dodgeUntil && random.NextDouble() < .95f - profile.Boldness * .3f)
            {
                friendlyShot = EstimateBearing(source.Position);
                dodgeUntil = time + profile.Range(1.3f, 3.2f);
                partner = null;
            }
            return;
        }
        float now = Time.realtimeSinceStartup;
        threatenUntil = now + 3;
        NextDecision = Mathf.Min(NextDecision, now + profile.Reaction * .45f);
        if (Player.RoleBase is IFpcRole fpc && (ridingLift || MovingCabin(fpc.FpcModule) != null))
        {
            RememberShot(source.Position, EstimateBearing(source.Position));
            alertUntil = now + .85f;
            NextDecision = Mathf.Min(NextDecision, now);
        }
        if (seen && visibleEnemy == null) Hear(source, source.Position, true);
    }

    internal void Think(float now)
    {
        panelLook = null;
        aimingAtControl = false;
        NextDecision = now + profile.Range(.12f, .215f);
        if (turretAim != null && (now >= holdAimUntil || Intent != Intent.Fight || Goal.HasValue ||
            visibleEnemy == null || Player.IsDisarmed || WarheadWarning)) LowerSights();
        if (now >= nextPerk)
        {
            nextPerk = now + profile.Range(1.7f, 3.2f);
            PickScpUpgrade();
        }
        if (Player.Role == RoleTypeId.Scp079)
        {
            Intent = Intent.Support;
            if (now >= nextSupport) { nextSupport = now + profile.Range(1.2f, 2.2f); SupportCamera(); }
            return;
        }
        if (Player.RoleBase is not IFpcRole fpc || !fpc.FpcModule.ModuleReady) return;
        if (Player.IsHuman)
        {
            float previousPitch = Pitch;
            if (Cries.BeginHunt(now, AlphaWarheadController.Detonated, Service.OnlyShyAlive))
            {
                pitch = previousPitch;
                escapeCommitUntil = 0;
                Journal?.Emit("npc.shy_hunt", new { profile.Boldness, profile.SelfPreservation });
            }
            Cries.Update(now);
        }
        if (Motor != fpc.FpcModule.Motor)
        {
            Motor = fpc.FpcModule.Motor;
            NpcService.Motors[Motor] = this;
            var body = fpc.FpcModule.CharController;
            body.stepOffset = Mathf.Min(body.height, DefaultStepHeight(Motor));
        }
        if (MovingCabin(fpc.FpcModule) != null)
        {
            ObserveCabin(now);
            return;
        }
        var current = Service.Map.At(Player);
        if (current != area && area != null && current != null && !ridingLift)
        {
            var doorway = passage?.From == area && passage.To == current ? passage :
                area.Exits.Find(edge => edge.To == current && (edge.Door != null || edge.Opening != null));
            if (doorway is { Lift: null } && (doorway.Door != null || doorway.Opening != null) &&
                (Player.Position - doorway.Entrance).sqrMagnitude < 9f)
            {
                float depth = Vector3.Dot(Flat(Player.Position - doorway.Entrance),
                    (doorway.Across(1f) - doorway.Entrance).normalized);
                if (!TransitRules.ClearedDoor(depth, crossing && passage == doorway, crossUntil - now) &&
                    !(avoid.TryGetValue(doorway, out float retry) && now < retry))
                {
                    current = area;
                    if (!crossing && !CombatStep && (passage == doorway || passage == null && depth >= 0f &&
                        Goal is { } aim && Vector3.Dot(Flat(aim - doorway.Entrance), doorway.Across(1f) - doorway.Entrance) > .25f))
                    {
                        passage = doorway;
                        CommitCrossing(now);
                    }
                }
            }
        }
        ReadMap(current, now);
        if (GuardOldManPosition(current, now)) return;
        CheckSpacing();
        if (current != area)
        {
            if (area != null)
            {
                visited[area] = now;
                if (current != null) Service.RecordCrossing();
                if (current != null) RoomsCrossed++;
            }
            if (!crossing && current != null && passage is { Lift: null } step && step.From == area && step.To == current &&
                (step.Door != null || step.Opening != null) && Flat(Player.Position - step.Entrance).sqrMagnitude < 9f &&
                Mathf.Abs(Player.Position.y - step.Entrance.y) < 2.4f)
                CommitCrossing(now);
            if (current != null && !ridingLift) EnterRoom(area, current, now);
            area = current;
            if (!crossing && !approachLocked && !ridingLift) departure = null;
            leaveAfter = now + (RoomsCrossed == 0 ? profile.Range(2f, 5f) : profile.Range(9f, 19f));
            RefreshRoute();
        }
        string mode = RoundParticipants.Mode;
        ReadDisplays(now);
        bool warhead = WarheadWarning;
        bool onSurface = area?.Room.Zone == FacilityZone.Surface;
        bool canEvacuate = mode != "hideandseek" && !RoundParticipants.IsCarrier(Player);
        bool emergency = canEvacuate && !onSurface &&
            (warhead && !AlphaWarheadController.Detonated || DecontaminationWarning && area?.Room.Zone == FacilityZone.LightContainment);
        if (canEvacuate && warhead && onSurface && passage is { Lift: { } lift } pending &&
            pending.From.Room.Zone == FacilityZone.Surface && pending.To.Room.Zone != FacilityZone.Surface &&
            (!ridingLift || lift.IsReadyForUserInput && lift.DestinationDoor == pending.Door))
            RejectPassage(pending, now, "warhead");
        if (emergency != evacuating)
        {
            evacuating = emergency;
            if (emergency)
            {
                avoid.Clear();
                ResetBeamResponse();
            }
            if (!crossing && !ridingLift && openThreshold == null)
            {
                approachLocked = false;
                RefreshRoute();
            }
            travel = departure = null;
            searchCorner = null;
            surfaceStep = null;
            CancelSearch();
        }
        InspectThresholds(now);
        if (crossing || (ridingLift || approachLocked) && passage?.Lift != null)
        {
            if (ridingLift) ObserveCabin(now);
            else if (evacuating || passage?.Lift != null) Observe(now);
            UpdateRoute(now);
            return;
        }
        if (area == null)
        {
            if (passage?.Lift != null)
            {
                Observe(now);
                UpdateRoute(now);
            }
            else { walking = false; Input = Vector3.zero; Goal = null; }
            return;
        }
        if (area.Room.Name == RoomName.Pocket && area.PocketExits.Count > 0)
        {
            ChoosePocketExit(now);
            UpdateRoute(now);
            return;
        }

        if (!Player.IsDisarmed) boundTo = null;
        RefreshCards();
        Observe(now);
        if (TryLandingChoice(now)) return;
        if (mode == "plain" && !emergency) TuneRadio(now);
        if (canEvacuate && (warhead || AlphaWarheadController.Detonated) && onSurface &&
            !(Player.IsDisarmed && Player.DisarmedBy is { IsAlive: true }))
        {
            ThinkSurfaceSurvivor(now);
            UpdateRoute(now);
            return;
        }
        if (emergency && !(Player.IsDisarmed && Player.DisarmedBy is { IsAlive: true }))
        {
            if (warhead && visibleEnemy == null && TryEmergencyShutdown(now)) { UpdateRoute(now); return; }
            Evacuate(now);
            UpdateRoute(now);
            return;
        }
        if (Cries.Fleeing(now) && !Player.IsDisarmed && (Cries.Careful || visibleEnemy == null))
        {
            Flee(cryOrigin, now);
            UpdateRoute(now);
            return;
        }
        if (Cries.Response == CryResponse.Alert && now < alertUntil && !Player.IsDisarmed &&
            Player.CurrentItem == null && FindGun() is { } gun) Equip(gun, now);
        if (TryCardRevenge(now) || TryReprisal(now)) { UpdateRoute(now); return; }
        if (ThinkRoundActions(now, mode)) { UpdateRoute(now); return; }
        if (mode == "hideandseek") ThinkHide(now);
        else if (mode == "paravoz") ThinkTrain(now);
        else if (mode == "escort") ThinkEscort(now);
        else ThinkFacility(now);
        if (mode != "hideandseek" && !Player.IsDisarmed && !ridingLift &&
            (mode != "escort" || !RoundParticipants.IsEscortGuard(Player)) &&
            !RoundParticipants.IsCarrierIsolated(Player))
        {
            if (now < dodgeUntil && visibleEnemy == null) Flee(friendlyShot, now);
            else if (travel == null && !crossing && !approachLocked && now >= leaveAfter && !TrackingPrey(now) &&
                searchCorner == null && Intent is Intent.Explore or Intent.Search or Intent.Loot or Intent.Follow &&
                (Intent != Intent.Loot || Goal.HasValue && supplies is { } loot && !UsefulLoot.IsCard(loot.Type)))
                LeaveRoom(now);
        }
        RestoreSidearm(now);
        ReadWhileWalking(now);
        UpdateRoute(now);
    }

    private void LeaveRoom(float now)
    {
        if (departure != null && now >= departureUntil)
        {
            avoid[departure] = now + 12f;
            departure = null;
        }
        if (departure == null || float.IsPositiveInfinity(Passable(departure)))
        {
            departure = null;
            float best = float.NegativeInfinity;
            foreach (var edge in area!.Exits)
            {
                if (!KnowsEntrance(edge) || float.IsPositiveInfinity(Passable(edge))) continue;
                float score = profile.Range(0, 2) - Crowding(edge.Entrance);
                score += InterestIn(edge, now) - DoorLoopCost(edge, now, Intent.Explore);
                if (!KnowsPassage(edge) || !visited.ContainsKey(edge.To)) score += 3;
                if (IsRecentReverse(edge, now)) score -= 8;
                if (edge == passage) score += 2;
                if (score > best) { best = score; departure = edge; }
            }
            departureUntil = now + (departure?.Lift == null ? 12f : 65f);
            liftSince = now;
            repath = stuckSince = 0;
        }
        if (departure == null) { leaveAfter = now + 1.5f; return; }
        Set(Intent.Explore, departure.Lift != null ? departure.LandingExit : departure.Across(2.4f), run: true);
        passage = departure;
        goalArea = departure.To;
        plannedGoal = Goal!.Value;
        rescanRoute = now + 1;
    }

    private void ThinkHide(float now)
    {
        bool hunter = RoundParticipants.IsHunter(Player);
        if (hunter)
        {
            if (!RoundParticipants.HuntStarted)
            {
                WaitInTower(now);
                return;
            }
            Pursue(now, swift: true);
            return;
        }

        if (visibleEnemy != null && RoundParticipants.HuntStarted && observationStart < now)
        {
            hideout = null;
            triedClimbing = false;
            TryFlash(visibleEnemy, now);
            Flee(visibleEnemy.Position, now);
            return;
        }
        if (hideout is { } spot && Intent == Intent.Hide)
        {
            if (Flat(Player.Position - spot).sqrMagnitude < 2.6f)
            {
                Vector3 look = FindClimbingWall(now);
                Set(Intent.Hide, null, false, true, look);
            }
            else Set(Intent.Hide, spot, false, true);
            return;
        }
        hideout = ChooseHidingSpot(now);
        Set(Intent.Hide, hideout, !RoundParticipants.HuntStarted, RoundParticipants.HuntStarted);
    }

    private void WaitInTower(float now)
    {
        Vector3 start = towerStart ??= Player.Position;
        if (now >= wanderAt)
        {
            Vector3 offset = new(profile.Range(-2f, 2f), 0, profile.Range(-2f, 2f));
            Vector3 point = start + offset;
            wanderAt = now + profile.Range(3.2f, 7f);
            Set(Intent.Wait, ClearLine(Player.Position, point) && FacilityMap.Floor(point, out _) ? point : start);
        }
    }

    private Vector3 FindClimbingWall(float now)
    {
        Vector3 eye = Player.Camera.position;
        Vector3 forward = Flat(Player.Camera.forward).normalized;
        if (climbUntil > now) return eye + forward + Vector3.up;
        if (!triedClimbing && random.NextDouble() < profile.Curiosity)
        {
            triedClimbing = true;
            for (int i = 0; i < 4; i++)
            {
                Vector3 direction = Quaternion.Euler(0, i * 90f, 0) * forward;
                if (!Physics.Raycast(eye, direction, out var hit, .42f, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) ||
                    Mathf.Abs(hit.normal.y) > .25f) continue;
                climbUntil = now + profile.Range(.55f, 1.2f);
                return eye + direction + Vector3.up * .8f;
            }
        }
        triedClimbing = true;
        return eye + forward * 2f;
    }

    private Vector3 ChooseHidingSpot(float now)
    {
        Vector3 best = Player.Position;
        float score = float.NegativeInfinity;
        var choices = area!.Exits.Where(e => visited.ContainsKey(e.To) && e.To.Room.Zone == area.Room.Zone && Passable(e) < 70)
            .Select(e => e.To).Distinct().Take(5).Append(area);
        foreach (var room in choices)
        {
            var spots = Service.Map.Places(room);
            for (int i = 0; i < spots.Count; i++)
            {
                var point = spots[i];
                float value = room.Concealment[i] - Crowding(point) * 2.5f;
                value += profile.Range(-.7f, .7f) - Vector3.Distance(Player.Position, point) * .035f;
                if (room != area && visited.TryGetValue(room, out float at) && now - at < 5f) value -= 1f;
                if (value > score) { score = value; best = point; }
            }
        }
        return best;
    }

    private void ThinkTrain(float now)
    {
        if (RoundParticipants.IsCarrier(Player))
        {
            if (RoundParticipants.IsCarrierIsolated(Player)) { Set(Intent.Wait, null); return; }
            Pursue(now, swift: true);
            return;
        }
        if (RoundParticipants.IsCarrierHunter(Player))
        {
            if (TryCombat(now, allowFlight: false)) return;
            if (TryTuneGun(now)) return;
            Pursue(now, swift: false);
            return;
        }
        if (visibleEnemy != null && observationStart < now) { Flee(visibleEnemy.Position, now); return; }
        EscapeOrLoot(now, true);
    }

    private void ThinkEscort(float now)
    {
        if (Player.IsSCP) { if (!PlanScpAbility(now)) Pursue(now, swift: false); return; }
        if (Player.IsDisarmed && Player.DisarmedBy is { IsAlive: true } guard)
        {
            FollowCaptor(guard, now);
            return;
        }
        if (TryCombat(now, allowFlight: false)) return;
        if (RoundParticipants.IsEscortGuard(Player))
        {
            if (RegroupWithPrisoners(now)) return;
            if (TryTuneGun(now)) return;
            EscapeOrLoot(now, false, Intent.Escort);
        }
        else if (!TryTuneGun(now)) Wander(now, Intent.Search, false);
    }

    private void ThinkFacility(float now)
    {
        if (Player.IsSCP)
        {
            if (!PlanScpAbility(now) && (TrackingPrey(now) || !TryGenerator(now) && !CheckReinforcementGate(now)))
                Pursue(now, swift: false);
            return;
        }
        if (Player.IsDisarmed && Player.DisarmedBy is { IsAlive: true } guard)
        {
            FollowCaptor(guard, now);
            return;
        }
        if (RoundParticipants.IsCouncilAgent(Player))
        {
            ThinkCouncilAgent(now);
            return;
        }
        if (area!.Room.Zone == FacilityZone.Surface && Player.Team is Team.FoundationForces or Team.ChaosInsurgency &&
            !returnToPanel && Intent != Intent.Escort && !AlphaWarheadController.Detonated)
        {
            if (TryCombat(now, allowFlight: false)) return;
            if (TryWarhead(now)) return;
            if (Player.Team == Team.FoundationForces && EscortPrisoner(now)) return;
            TryEnterFacility(now);
            return;
        }
        bool armedPrisoner = Player.Team == Team.FoundationForces &&
            visibleEnemy is { Role: RoleTypeId.ClassD, IsDisarmed: false } prisoner && ArmedPrisoner(prisoner);
        if (TryDetain(now) || TryCombat(now, allowFlight: !armedPrisoner)) return;
        if (visibleEnemy == null && TryPrepareMicro(now)) return;
        if (visibleEnemy == null && now < escapeCommitUntil && Intent == Intent.Retreat &&
            Goal is { } away && (away - Player.Position).sqrMagnitude > 2.25f && !RecentlyFailed(away, now))
        {
            Set(Intent.Retreat, away, true);
            return;
        }
        if (visibleEnemy != null && observationStart > now)
        {
            Set(Intent.Search, walking && !crossing ? steeringGoal : null, sprint, aim: AimPoint(visibleEnemy));
            NextDecision = Mathf.Min(NextDecision, observationStart);
            return;
        }
        if (TryHeal(now)) return;
        if (ContinueWeaponSearch(now)) return;
        if (RoundParticipants.BlackoutActive) UseFlashlight(now);
        if (TryLeaveDeploymentGate(now)) return;
        if ((Service.Refinement.Find(this) is { Done: false } ||
            area.Room.Name == RoomName.Lcz914 && cardGoal == CardGoal.O5 &&
            Player.Role is RoleTypeId.ClassD or RoleTypeId.Scientist) && TryUpgradeCard(now)) return;
        if (CheckReinforcementGate(now) || TryWaitForRefiningPartner(now) || TryRecallSupply(now)) return;
        if (Player.Role is RoleTypeId.ClassD or RoleTypeId.Scientist)
        {
            if (TryWarhead(now) || TryGenerator(now)) return;
            EscapeOrLoot(now, threatenUntil > now);
            return;
        }
        if (Player.Team == Team.FoundationForces && EscortPrisoner(now)) return;
        if (lastPassage is { Lift: not null } arrival && arrival.From.Room.Zone == FacilityZone.Surface &&
            arrival.To == area && !WarheadWarning && Advance(now, FacilityZone.HeavyContainment, Intent.Patrol, true)) return;
        if (area?.Room.Zone == FacilityZone.Surface && !willArmWarhead && TryEnterFacility(now)) return;
        if (TryWarhead(now) || TryGenerator(now)) return;
        if (Player.Role == RoleTypeId.FacilityGuard && area != null && area.Room.Zone != patrolZone &&
            (area.Room.Name == RoomName.HczCheckpointToEntranceZone || area.Exits.Exists(e =>
                KnowsPassage(e) && e.To.Room.Zone != area.Room.Zone && e.To.Room.Zone != FacilityZone.Surface)) && TryPatrol(now)) return;
        if (now >= threatenUntil && now >= dodgeUntil && TryTuneGun(now)) return;
        if (now >= threatenUntil && now >= alertUntil &&
            (TryInspectCandyLab(now) || TryLoot(now, false) || TryLocker(now) || SweepForSupplies(now))) return;
        if (Investigate(now, false)) return;
        if (Player.Role == RoleTypeId.FacilityGuard && TryPatrol(now)) return;
        if (Player.Room?.Zone == FacilityZone.Surface && TryEnterFacility(now)) return;
        var destination = RoamingDestination(now);
        if (area!.Room.Zone == destination && TryFollow(now)) return;
        if (!Advance(now, destination, Intent.Patrol, false)) Wander(now, Intent.Explore, false);
    }

    private void ThinkCouncilAgent(float now)
    {
        seeksWeapon = true;
        bool armed = FindGun() != null || HasSpecialWeapon();
        if (armed || visibleEnemy is { } threat && (LooksLikeScp(threat) || threat.CurrentItem is FirearmItem))
            if (TryCombat(now, allowFlight: false)) return;
        if (TryHeal(now)) return;
        if (RoundParticipants.BlackoutActive) UseFlashlight(now);
        if (armed && forgetAt > now)
        {
            Pursue(now, swift: true);
            return;
        }
        if (area!.Room.Zone == FacilityZone.Surface && !AlphaWarheadController.Detonated)
        {
            TryEnterFacility(now);
            return;
        }
        if (TryGenerator(now)) return;
        if (TryLoot(now, !armed) || TryLocker(now)) return;
        if (!armed && (TryInspectCandyLab(now) || VisitKnownArmory(now) || TryUpgradeCard(now))) return;
        if (SweepForSupplies(now)) return;
        if (armed) Pursue(now, swift: true);
        else Advance(now, RoamingDestination(now), Intent.Search, true);
    }

    private bool TryPatrol(float now)
    {
        var destination = now >= roamAfter ? RoamingDestination(now) : patrolZone;
        if (DecontaminationWarning && destination == FacilityZone.LightContainment) destination = FacilityZone.HeavyContainment;
        var current = area!.Room.Zone;
        if (current == FacilityZone.Entrance && destination == FacilityZone.LightContainment ||
            current == FacilityZone.LightContainment && destination == FacilityZone.Entrance)
            destination = FacilityZone.HeavyContainment;
        return Advance(now, destination, Intent.Patrol, current != destination);
    }

    private void Evacuate(float now)
    {
        if (TryFindGateLift(now, Intent.Escape)) return;
        var zone = area!.Room.Zone;
        var next = zone == FacilityZone.LightContainment ? FacilityZone.HeavyContainment :
            zone == FacilityZone.HeavyContainment ? FacilityZone.Entrance : FacilityZone.Surface;
        if (Advance(now, next, Intent.Escape, true)) return;
        if (Player.IsHuman && (TryLoot(now, true) || TryLocker(now))) return;
        Wander(now, Intent.Search, true);
    }

    private bool TryEnterFacility(float now)
    {
        if (area == null) return false;
        WalkSurface(now, Intent.Patrol, evacuating: false, enterFacility: true);
        return true;
    }

    private bool TryFollow(float now)
    {
        if (partner != null && RepeatingEntrance(now, partnerPosition - Player.Position))
        {
            partner = null;
            nextSupport = now + profile.Range(4f, 9f);
            return false;
        }
        if (partner != null && !CanSeeTarget(partner))
        {
            if (now < partnerUntil && (partnerPosition - Player.Position).sqrMagnitude > 4f)
            {
                Set(Intent.Follow, partnerPosition);
                return true;
            }
            partner = null;
        }
        if (partner == null)
        {
            if (now < wanderAt || now < nextSupport) return false;
            nextSupport = now + profile.Range(2f, 5f);
            if (random.NextDouble() < profile.Boldness * (now < listeningUntil ? .36f : .7f)) return false;
            float best = 140f;
            foreach (var other in Service.Scene)
            {
                if (other == Player || !other.IsAlive || ApparentRole(Player, other).GetTeam() != Player.Team) continue;
                float square = (other.Position - Player.Position).sqrMagnitude;
                if (square < best && CanSeeTarget(other) && Vector3.Dot(other.Camera.forward, Player.Camera.forward) > .1f)
                    (best, partner) = (square, other);
            }
            if (partner == null) return false;
            lastPartnerMove = now;
            partnerPosition = partner.Position;
        }
        if ((partner.Position - partnerPosition).sqrMagnitude > .6f)
        {
            lastPartnerMove = now;
            partnerPosition = partner.Position;
        }
        if (now - lastPartnerMove > 2f + 3f * (1f - profile.Boldness) ||
            (partner.Position - Player.Position).sqrMagnitude > 225f)
        {
            partner = null;
            nextSupport = now + 5f;
            return false;
        }
        partnerUntil = now + 1.4f + 2.2f * profile.Intelligence;
        Vector3 point = partner.Position - Flat(partner.Camera.forward) * (2.4f + profile.Boldness) +
            partner.Camera.right * profile.Bias * 1.1f;
        if (!ClearLine(partner.Position, point)) point = partner.Position;
        Set(Intent.Follow, (point - Player.Position).sqrMagnitude < 3f ? null : point);
        return true;
    }

    private void Pursue(float now, bool swift)
    {
        if (visibleEnemy != null && observationStart <= now)
        {
            Vector3 target = visibleEnemy.Position;
            if (Player.IsSCP && !ObservedStatue && BreakStalemate(visibleEnemy, now)) return;
            if (Player.Role == RoleTypeId.Scp096 && !CanSwing096())
            {
                if ((target - Player.Position).sqrMagnitude < 16)
                { Set(Intent.Ambush, null, false, true, Player.Position - Vector3.up); return; }
                Set(Intent.Ambush, target, false, true, target);
                return;
            }
            Set(Intent.Fight, target, swift || (target - Player.Position).sqrMagnitude > 18f, false, AimPoint(visibleEnemy));
            return;
        }
        if (visibleEnemy != null && TrackingPrey(now))
        {
            Set(Intent.Search, memory, true, aim: AimPoint(visibleEnemy));
            NextDecision = Mathf.Min(NextDecision, observationStart);
            return;
        }
        if (Investigate(now, swift || TrackingPrey(now))) return;
        if (!Advance(now, RoamingDestination(now), Intent.Search, swift)) Wander(now, Intent.Search, swift);
    }

    private bool TryCombat(float now, bool allowFlight)
    {
        if (visibleEnemy is not { } target || observationStart > now) return false;
        Vector3 delta = target.Position - Player.Position;
        if (Cries.Hunting && target.Role == RoleTypeId.Scp096) allowFlight = false;
        bool anomaly = LooksLikeScp(target);
        bool frightened = anomaly && allowFlight && profile.Boldness < (Soldier ? .34f : .72f);
        if (TryPerkGrenade(target, now, delta)) return true;
        if (TrySpecialCombat(target, now, delta, frightened)) return true;
        if (FindGun() == null || frightened || allowFlight && Player.Health < Player.MaxHealth * (.66f - profile.Boldness * .35f))
        {
            if (anomaly && allowFlight)
                escapeCommitUntil = now + .7f + 1.2f * profile.SelfPreservation + profile.Range(0f, .6f);
            Flee(target.Position, now, target.Role == RoleTypeId.Scp173 ? AimPoint(target) : null);
            return true;
        }

        float meters = delta.magnitude;
        if (HoldFiringLine(target, meters, now)) return true;
        if (turretAim != null) LowerSights();
        if (now >= nextStrafe)
        {
            nextStrafe = now + profile.Range(.65f, 1.35f);
            strafeSide = -strafeSide;
        }
        Vector3 away = -Flat(delta).normalized;
        Vector3 side = Vector3.Cross(Vector3.up, away) * strafeSide;
        bool retreat = meters < (anomaly ? 15f + 6f * (1f - profile.Boldness) : 5f);
        Vector3 position = Player.Position;
        Vector3 preferred = position;
        if (retreat || Soldier || meters <= 14f)
        {
            Vector3 longitudinal = retreat ? away : meters > 14f ? -away * .65f : Vector3.zero;
            foreach (int sign in LaneSides)
            {
                Vector3 candidate = position + (longitudinal + side * (sign * .85f)).normalized * 2.2f;
                if (!CanWalkDirect(position, candidate, false, null)) continue;
                preferred = candidate;
                break;
            }
            if (retreat && preferred == position && CanWalkDirect(position, position + away * 2, false, null))
                preferred = position + away * 2;
        }
        else
        {
            Vector3 step = position - away * 2.2f;
            if (CanWalkDirect(position, step, false, null)) preferred = step;
        }
        if (!retreat && meters > 9f && now < threatenUntil && profile.Boldness < .56f &&
            TryCover(target, out Vector3 cover))
            preferred = cover;
        Set(Intent.Fight, preferred, false, false, AimPoint(target));
        return true;
    }

    private bool TryCover(Player threat, out Vector3 cover)
    {
        Vector3 position = Player.Position;
        cover = position;
        float best = 7 * 7;
        foreach (var spot in Service.Map.Places(area!))
        {
            float square = (spot - position).sqrMagnitude;
            if (square > best || square < .5f) continue;
            if (!ClearLine(position + Vector3.up * .6f, spot + Vector3.up * .75f) ||
                ClearLine(threat.Camera.position, spot + Vector3.up * 1.1f)) continue;
            cover = spot;
            best = square;
        }
        return best < 7 * 7;
    }

    private void Flee(Vector3 threat, float now, Vector3? watch = null)
    {
        if (Intent == Intent.Retreat && Goal is { } route && now < wanderAt && Vector3.Distance(Player.Position, route) > 2f)
        {
            Set(Intent.Retreat, route, true, aim: watch);
            return;
        }
        FacilityMap.Passage? best = null;
        float bestScore = float.NegativeInfinity;
        foreach (var edge in area!.Exits)
        {
            if (beamResponse.Withdrawing && (edge.Lift != null ||
                (edge.Across(2) - threat).sqrMagnitude < (Player.Position - threat).sqrMagnitude)) continue;
            if (!KnowsEntrance(edge) || Passable(edge) >= 70) continue;
            float score = Vector3.Distance(edge.Across(2), threat);
            if (KnowsPassage(edge) && edge.Lift == null) score += Vector3.Distance(edge.To.Center, threat) * .35f;
            if (KnowsPassage(edge) && visited.TryGetValue(edge.To, out float at) && now - at < 2f) score -= 4;
            if (score + profile.Range(-1, 1) > bestScore) { best = edge; bestScore = score; }
        }
        Vector3 away = Vector3.ProjectOnPlane(Player.Position - threat, Vector3.up).normalized;
        wanderAt = now + 1.5f;
        if (best != null && FollowPassage(best, now, Intent.Retreat, true))
        {
            if (watch.HasValue) { keepAim = true; lookGoal = watch.Value; }
            return;
        }
        Vector3 position = Player.Position;
        Vector3 side = Vector3.Cross(Vector3.up, away) * (profile.Bias >= 0 ? 1f : -1f);
        for (int i = 0; i < 5; i++)
        {
            Vector3 step = i == 0 ? away : i < 3 ? (away + (i == 1 ? side : -side)).normalized :
                i == 3 ? side : -side;
            Vector3 point = position + step * 2.4f;
            if (RecentlyFailed(point, now) || Service.Map.At(point) != area || !CanWalkDirect(position, point, false, null)) continue;
            Set(Intent.Retreat, point, true, aim: watch);
            return;
        }
        SurveyRoom(now, Intent.Retreat, true);
    }

    private void EscapeOrLoot(float now, bool urgent, Intent intent = Intent.Escape)
    {
        if (area?.Room.Zone == FacilityZone.Surface)
        {
            WalkSurface(now, intent, evacuating: true);
            return;
        }
        if (TryFindGateLift(now, intent)) return;
        FacilityZone desired = area!.Room.Zone switch
        {
            FacilityZone.LightContainment => FacilityZone.HeavyContainment,
            FacilityZone.HeavyContainment => FacilityZone.Entrance,
            _ => FacilityZone.Surface
        };
        bool hasAccess = Carries(desired == FacilityZone.Surface ? DoorPermissionFlags.ExitGates : DoorPermissionFlags.Checkpoints);
        bool atExit = false;
        foreach (var edge in area.Exits)
        {
            if (!KnowsEntrance(edge) || !(KnowsPassage(edge) ? edge.To.Room.Zone == desired :
                LeadsToZone(area.Room.Name, desired) && (edge.Lift != null || area.Room.Name == RoomName.HczCheckpointToEntranceZone)) ||
                float.IsPositiveInfinity(Passable(edge))) continue;
            if (!hasAccess && edge.Door != null && !SeesDoorway(edge.Door, edge.Entrance)) continue;
            atExit = true;
            break;
        }
        if (!atExit)
        {
            if (intent == Intent.Escape && TryInspectCandyLab(now)) return;
            if (intent != Intent.Escort && TryUpgradeCard(now)) return;
            if (intent == Intent.Escape && !urgent && VisitKnownArmory(now)) return;
            bool followingEscapeRoute = hasAccess && travel?.From == area && travelZone == desired && now < travelUntil;
            if (followingEscapeRoute && !urgent && !evacuating && intent == Intent.Escape &&
                ((openedShelf.HasValue || supplies != null) && TryLoot(now, false) || TryLocker(now, passing: true))) return;
            if (!followingEscapeRoute && (TryLoot(now, !hasAccess) || TryLocker(now) || SweepForSupplies(now))) return;
        }
        if (!Advance(now, desired, intent, urgent || profile.Boldness > .5f))
            Wander(now, Intent.Explore, urgent);
    }

    private void Wander(float now, Intent intent, bool run)
    {
        if (Intent == intent && Goal is { } point && (now < wanderAt || crossing || approachLocked) &&
            (Player.Position - point).sqrMagnitude > 2.1f)
        { Set(intent, point, run, !run && RoundParticipants.BlackoutActive); return; }

        FacilityMap.Passage? next = null;
        float best = float.NegativeInfinity;
        foreach (var edge in area!.Exits)
        {
            if (!KnowsEntrance(edge)) continue;
            float cost = Passable(edge);
            if (cost >= 70) continue;
            float score = profile.Range(0, 3) * profile.Curiosity - Crowding(edge.Entrance) * 1.3f;
            score += InterestIn(edge, now) - DoorLoopCost(edge, now, intent);
            score += KnowsPassage(edge) && visited.TryGetValue(edge.To, out float at) ? Mathf.Min((now - at) * .15f, 2.4f) - 2.5f : 2f;
            if (edge.Lift != null && Player.IsSCP) score -= 1f;
            if (IsRecentReverse(edge, now)) score -= 7f;
            if (score > best) { best = score; next = edge; }
        }
        if (next != null && !crossing && !approachLocked && !ridingLift &&
            SurveyBeforeReturning(next, now, area.Room.Zone))
        {
            SurveyRoom(now, intent, run);
            return;
        }
        if (next != null && profile.Range(0, 1) >= .24f * profile.Curiosity)
        {
            wanderAt = now + profile.Range(7f, 12f);
            FollowPassage(next, now, intent, run);
            return;
        }
        Vector3 target = RandomPoint(area!, now);
        if (next == null && TryLocker(now)) return;
        wanderAt = now + (next == null ? profile.Range(3.5f, 6.5f) : profile.Range(10f, 17f));
        if (next == null && (target - Player.Position).sqrMagnitude < 3f)
        {
            LookAround(now);
            return;
        }
        Set(intent, target, run, !run && RoundParticipants.BlackoutActive);
    }

    private Vector3 RandomPoint(FacilityMap.Area room, float now)
    {
        var spots = Service.Map.Places(room);
        Vector3 best = Player.Position;
        float score = float.NegativeInfinity;
        foreach (var spot in spots)
        {
            if (RecentlyFailed(spot, now) || (spot - Player.Position).sqrMagnitude < 3f || !CanInspect(spot + Vector3.up, 22f)) continue;
            float value = profile.Range(0, 4) - Crowding(spot);
            if (Goal is { } goal && (goal - spot).sqrMagnitude < 3f) value -= 3;
            if (value > score) (best, score) = (spot, value);
        }
        return best;
    }

    private void Set(Intent intent, Vector3? goal, bool run = false, bool quiet = false, Vector3? aim = null,
        [System.Runtime.CompilerServices.CallerMemberName] string source = "")
    {
        if (intent != Intent.Loot) CancelSearch();
        Goal = goal;
        Intent = intent;
        decision = source;
        sprint = run;
        stealth = quiet;
        keepAim = aim.HasValue;
        if (aim.HasValue) lookGoal = aim.Value;
    }
}

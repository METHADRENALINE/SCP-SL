using Interactables.Interobjects;
using MapGeneration;
using Methadrenaline.Server;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private ElevatorChamber? berthCabin;
    private ElevatorChamber? alertCabin;
    private Vector3 localShot;
    private readonly float[] berthClearance = new float[9];
    private Vector3 localBerth;
    private float nextBerth;
    private float waitForBoarding, reversalAfter, landingChoiceUntil, watchPanelUntil, glanceUntil;
    private bool allyBehind, alarmChecked, returningFromThreat, checkingPursuit, signalReady;
    private FacilityMap.Passage? lastArrival;
    private ElevatorPanel? watchedPanel;

    private void ResetCabinChoices()
    {
        waitForBoarding = reversalAfter = landingChoiceUntil = watchPanelUntil = glanceUntil = 0;
        lastArrival = null;
        alertCabin = null;
        watchedPanel = null;
        allyBehind = alarmChecked = returningFromThreat = checkingPursuit = signalReady = false;
    }

    private void BeginBoarding(ElevatorChamber lift, float now)
    {
        alarmChecked = returningFromThreat = allyBehind = false;
        waitForBoarding = now + .65f;
        if (visibleEnemy != null || Player.IsDisarmed || now < threatenUntil ||
            WarheadWarning && AlphaWarheadController.TimeUntilDetonation < 13f) return;
        var cabin = lift.WorldspaceBounds;
        if (Player.Team == Team.FoundationForces && !strandsPrisoner && now >= guardFlightUntil &&
            (Intent == Intent.Escort || RoundParticipants.IsEscortGuard(Player)))
        {
            foreach (var captive in Service.Scene)
            {
                if (!captive.IsAlive || captive.DisarmedBy != Player || RoundParticipants.BraceletSequenceStarted(captive)) continue;
                if (CanSeeTarget(captive) ? cabin.Contains(captive.Position) : now - prisonerSeenAt > 6f) continue;
                waitForBoarding = now + DetentionPolicy.BoardingTime(profile.Intelligence, profile.SelfPreservation, evacuating);
                return;
            }
        }
        bool friend = partner != null && now < partnerUntil &&
            (partnerPosition - Player.Position).sqrMagnitude <= 81f && !cabin.Contains(partnerPosition);
        allyBehind = friend;
        foreach (var other in Service.Scene)
        {
            if (other == Player || !other.IsAlive || other.RoleBase is not IFpcRole ||
                (other.Position - Player.Position).sqrMagnitude > 81f || cabin.Contains(other.Position) ||
                !CanSeeTarget(other) || Enemies(Player, other) || Distrust(other)) continue;
            allyBehind = true;
            friend |= other == partner;
            if (friend) break;
        }
        float chance = (friend ? .62f : .14f) + .23f * profile.Intelligence;
        if (allyBehind && random.NextDouble() < chance)
            waitForBoarding = now + profile.Range(1.15f, evacuating ? 1.8f : 2.65f);
    }

    private bool CanSafelyDepart(ElevatorChamber lift)
    {
        if (!Service.CanDepartLift(lift)) return false;
        var opening = lift.DestinationDoor.transform.position;
        var inward = Flat(lift.WorldspaceBounds.Bounds.center - opening).normalized;
        foreach (var other in Service.Scene)
        {
            if (other == Player || !other.IsAlive || other.RoleBase is not IFpcRole) continue;
            Vector3 offset = other.Position - opening;
            if (Mathf.Abs(offset.y) > 2.2f || Flat(offset).sqrMagnitude > 1.35f) continue;
            if (Mathf.Abs(Vector3.Dot(offset, inward)) < .42f) return false;
        }
        return true;
    }

    private bool TurnBackFromThreat(FacilityMap.Passage arrived, ElevatorChamber lift, float now)
    {
        if (alarmChecked || now < reversalAfter || evacuating || !Player.IsHuman || Player.IsDisarmed ||
            WarheadWarning || AlphaWarheadController.Detonated ||
            DecontaminationWarning && arrived.From.Room.Zone == FacilityZone.LightContainment ||
            !lift.WorldspaceBounds.Contains(Player.Position)) return false;
        float risk = PursuitConfidence(now);
        bool danger = visibleEnemy is { } enemy && LooksLikeScp(enemy) && !lift.WorldspaceBounds.Contains(enemy.Position) &&
            (enemy.Position - Player.Position).sqrMagnitude < 144f && CanSeeTarget(enemy);
        if (!danger && now - lastCry > 1.25f && now - lastShy > .5f) return false;
        if (!danger && Cries.Nearby(now)) risk = Mathf.Max(risk, .68f);
        float chance = TransitRules.ReturnChance(profile.SelfPreservation,
            profile.Boldness, risk, danger);
        if (chance <= 0f) return false;
        alarmChecked = true;
        if (random.NextDouble() >= chance) return false;
        foreach (var back in arrived.To.Exits)
        {
            if (back.Lift != lift || back.To != arrived.From || back.Door != arrived.Destination) continue;
            SetThreshold(null);
            travel = departure = null;
            travelled.Add(arrived);
            travelled.Add(back);
            passage = back;
            liftSince = boardedAt = now;
            waitForBoarding = now + .16f;
            reversalAfter = now + profile.Range(22f, 35f);
            returningFromThreat = true;
            allyBehind = false;
            avoid[arrived] = now + profile.Range(18f, 26f);
            Set(Intent.Retreat, back.LandingExit, true);
            SteerToBerth(lift, now);
            return true;
        }
        return false;
    }

    private void NoticeLanding(FacilityMap.Passage arrived, ElevatorChamber lift, float now)
    {
        lastArrival = null;
        watchedPanel = null;
        if (Player.IsDisarmed || visibleEnemy != null || now < threatenUntil ||
            RoundParticipants.Mode is "hideandseek" or "paravoz") return;
        bool rescue = Player.IsHuman && allyBehind && (WarheadWarning &&
            arrived.To.Room.Zone == FacilityZone.Surface || DecontaminationWarning &&
            arrived.From.Room.Zone == FacilityZone.LightContainment);
        bool delay = Player.IsSCP && !allyBehind && arrived.From.Room.Zone != arrived.To.Room.Zone &&
            !WarheadWarning && !DecontaminationWarning;
        checkingPursuit = returningFromThreat || !rescue && Player.IsHuman && now >= reversalAfter &&
            !evacuating && !WarheadWarning && arrived.From.Room.Zone != arrived.To.Room.Zone &&
            random.NextDouble() < .06f * profile.Curiosity + PursuitConfidence(now) * (.5f + .45f * profile.SelfPreservation);
        if (!checkingPursuit && ((!rescue && !delay) || random.NextDouble() >= .12f + .46f * profile.Intelligence)) return;
        lastArrival = arrived;
        landingChoiceUntil = now + profile.Range(1.35f, 2.35f);
        if (!checkingPursuit) return;
        watchedPanel = LiftButton(lift, arrived.Destination);
        watchPanelUntil = now + 12f;
        glanceUntil = now + profile.Range(.55f, 1.15f);
        signalReady = false;
    }

    private void ObserveLiftSignal(float now)
    {
        if (watchedPanel == null || now >= watchPanelUntil) return;
        Vector3 point = ControlCenter(watchedPanel);
        if (!CanInspect(point + (Player.Camera.position - point).normalized * .24f, 12f)) return;
        bool ready = watchedPanel.AssignedChamber.IsReadyForUserInput;
        if (signalReady && !ready)
        {
            RegisterLiftSignal(now);
            watchedPanel = null;
        }
        signalReady = ready;
    }

    private bool TryLandingChoice(float now)
    {
        if (lastArrival is not { Lift: { } lift, Destination: { } exit } arrived) return false;
        var panel = LiftButton(lift, exit);
        if (now >= landingChoiceUntil || Player.IsDisarmed || area != arrived.To || panel == null ||
            visibleEnemy != null || now < threatenUntil || Cries.Fleeing(now) ||
            WarheadWarning && AlphaWarheadController.TimeUntilDetonation < 9f)
        {
            lastArrival = null;
            return false;
        }
        ObserveLiftSignal(now);
        if (checkingPursuit)
        {
            if (watchedPanel != null && (!signalReady || now < glanceUntil) && AimAtControl(panel, out var point))
            {
                Set(Intent.Wait, null);
                UpdateRoute(now);
                panelLook = point;
                return true;
            }
            lastArrival = null;
            if (!returningFromThreat && (watchedPanel != null || PursuitConfidence(now) < .32f) ||
                WarheadWarning || evacuating || random.NextDouble() >
                .32f + profile.Curiosity * .24f + PursuitConfidence(now) * .35f) return false;
            foreach (var alternate in arrived.To.Exits)
            {
                if (alternate.Lift == null || alternate.Lift == lift ||
                    !KnowsEntrance(alternate) && !CanInspect(alternate.Across(-.38f) + Vector3.up, 12f) ||
                    (KnowsPassage(alternate) ? alternate.To.Room.Zone != arrived.From.Room.Zone :
                        alternate.Lift.AssignedGroup is not (ElevatorGroup.GateA01 or ElevatorGroup.GateA02)) ||
                    float.IsPositiveInfinity(Passable(alternate))) continue;
                reversalAfter = now + profile.Range(22f, 35f);
                travel = alternate;
                travelClosest = float.PositiveInfinity;
                travelZone = arrived.From.Room.Zone;
                travelLimit = now + 38f;
                travelUntil = now + 18f;
                FollowPassage(alternate, now, Intent.Retreat, true);
                UpdateRoute(now);
                return true;
            }
            return false;
        }
        if (!CanReachLiftPanel(panel) || !lift.IsReadyForUserInput || lift.DestinationDoor != exit)
        {
            lastArrival = null;
            return false;
        }
        if (!Service.CanCallLift(lift, now) || !CanSafelyDepart(lift)) return false;
        if (!FaceLiftPanel(panel))
        {
            Set(Intent.Wait, null);
            UpdateRoute(now);
            panelLook = ControlCenter(panel);
            return true;
        }
        lastArrival = null;
        foreach (var other in Service.Scene)
            if (other != Player && other.IsAlive && (lift.WorldspaceBounds.Contains(other.Position) ||
                (other.Position - exit.transform.position).sqrMagnitude < 9f && CanSeeTarget(other))) return false;
        if (!PressControl(panel)) return false;
        Journal?.Emit("npc.lift", new { action = "send_away", area = arrived.To.Index, moving = !lift.IsReadyForUserInput }, panelLook);
        if (!lift.IsReadyForUserInput)
        {
            Service.HoldLift(lift, now);
            Service.RecordInteraction();
        }
        return false;
    }

    internal bool AboardForDeparture(ElevatorChamber cabin) =>
        ridingLift && passage?.Lift == cabin && passage.Destination != cabin.DestinationDoor &&
        cabin.WorldspaceBounds.Contains(Player.Position);

    private bool HasBoardingSpace(ElevatorChamber cabin)
    {
        var bounds = cabin.WorldspaceBounds;
        var width = bounds.Bounds.size;
        int capacity = Mathf.Clamp(Mathf.FloorToInt(width.x / .85f), 1, 3) *
            Mathf.Clamp(Mathf.FloorToInt(width.z / .85f), 1, 3);
        foreach (var other in Service.Scene)
        {
            if (other == Player || !other.IsAlive) continue;
            if (bounds.Contains(other.Position) && CanSeeTarget(other) ||
                Service.Find(other.ReferenceHub) is { } actor && actor.InLiftDoorway(cabin))
                if (--capacity == 0) return false;
        }
        return true;
    }

    private Vector3 Berth(ElevatorChamber cabin, float now)
    {
        var bounds = cabin.WorldspaceBounds;
        if (berthCabin != cabin || now >= nextBerth)
        {
            var extents = bounds.Bounds.extents;
            float width = Mathf.Max(0, extents.x - .55f), depth = Mathf.Max(0, extents.z - .55f);
            for (int i = 0; i < berthClearance.Length; i++) berthClearance[i] = 3f;
            foreach (var other in Service.Scene)
            {
                if (other == Player || !other.IsAlive) continue;
                var pos = other.Position;
                if (bounds.Contains(pos) && (CanSeeTarget(other) || (pos - Player.Position).sqrMagnitude < 1f))
                    AccountFor(bounds.WorldToLocal(pos));
            }
            float best = float.NegativeInfinity;
            int offset = Player.PlayerId % berthClearance.Length;
            Vector3 previous = localBerth;
            for (int i = 0; i < berthClearance.Length; i++)
            {
                int cell = (i + offset) % berthClearance.Length;
                var candidate = Seat(cell);
                float score = berthClearance[cell] + (berthCabin == cabin && previous == candidate ? .35f : 0f);
                if (score <= best) continue;
                best = score;
                localBerth = candidate;
            }
            Vector3 Seat(int i) => new((i % 3 - 1) * width, 0, (i / 3 - 1) * depth);
            void AccountFor(Vector3 occupant)
            {
                occupant.y = 0;
                for (int i = 0; i < berthClearance.Length; i++)
                    berthClearance[i] = Mathf.Min(berthClearance[i], (Seat(i) - occupant).sqrMagnitude);
            }
            nextBerth = now + profile.Range(1.3f, 2.2f);
            berthCabin = cabin;
        }
        var result = bounds.LocalToWorld(localBerth);
        result.y = Player.Position.y;
        return result;
    }

    private void SteerToBerth(ElevatorChamber cabin, float now)
    {
        steeringGoal = Berth(cabin, now);
        steeringOrigin = Player.Position;
        walking = Flat(steeringGoal - steeringOrigin).sqrMagnitude > .1f;
    }

    private void ObserveCabin(float now)
    {
        Observe(now);
        if (visibleEnemy == null && !TryReprisal(now, keepRoute: true)) TryCabinAid(now);
    }

    internal void RotateWithCabin(Quaternion rotation)
    {
        Yaw += Mathf.DeltaAngle(0f, rotation.eulerAngles.y);
        Input = rotation * Input;
        hitDirection = rotation * hitDirection;
    }

    private void RememberShot(Vector3 source, Vector3 estimate)
    {
        shotBearing = estimate;
        alertCabin = null;
        if (Player.RoleBase is not IFpcRole role) return;
        var cabin = MovingCabin(role.FpcModule) ?? passage?.Lift;
        if (cabin == null) return;
        var bounds = cabin.WorldspaceBounds;
        if (!bounds.Contains(Player.Position) || !bounds.Contains(source)) return;
        alertCabin = cabin;
        localShot = bounds.WorldToLocal(Vector3.Lerp(source, estimate, .35f));
    }

    private Vector3 CabinDoorLook(ElevatorChamber cabin)
    {
        var door = cabin.DestinationDoor;
        if (door == null) return Vector3.zero;
        var bounds = cabin.WorldspaceBounds;
        var offset = door.transform.InverseTransformDirection(door.transform.position - door.TargetPosition);
        var opening = cabin.transform.position + bounds.Rotation * offset;
        var outward = Flat(opening - bounds.Bounds.center).normalized;
        return Flat(opening - Player.Position) + outward * .35f;
    }

    private void StepInCabin(ElevatorChamber cabin, FirstPersonMovementModule module, float now)
    {
        var position = Player.Position;
        var bounds = cabin.WorldspaceBounds;
        Vector3 target = Berth(cabin, now);
        Vector3 look = Vector3.zero;
        bool combat = false;
        if (!grenadePrimed && EngageInTransit(now, true) && visibleEnemy is { IsAlive: true } enemy &&
            AimInCombat(enemy, now, true, ref look))
        {
            combat = true;
            var away = Flat(position - enemy.Position).normalized;
            var side = Vector3.Cross(Vector3.up, away);
            float drift = Mathf.Sin(now * (1.8f + profile.Boldness) + noisePhase);
            bool close = Player.IsSCP || Player.CurrentItem?.Type == ItemType.SCP1509;
            var desired = close && bounds.Contains(enemy.Position)
                ? enemy.Position + away * .95f + side * drift * .32f
                : target + away * (.35f + .4f * profile.SelfPreservation) + side * drift * .85f;
            var local = bounds.WorldToLocal(desired);
            var size = bounds.Bounds.extents;
            float x = Mathf.Max(0, size.x - .45f), z = Mathf.Max(0, size.z - .45f);
            target = bounds.LocalToWorld(new Vector3(Mathf.Clamp(local.x, -x, x), local.y, Mathf.Clamp(local.z, -z, z)));
        }
        var delta = Flat(target - position);
        module.CurrentMovementState = !combat && MoveQuietly(now) ? QuietState(module) : PlayerMovementState.Walking;
        Input = !ObservedStatue && delta.sqrMagnitude > .025f ? Vector3.ClampMagnitude(delta * 2f, 1f) : Vector3.zero;
        bool reacting = !combat && !grenadePrimed && hitReaction.Active(now);
        if (reacting) look = hitDirection;
        else if (!combat)
            look = now < alertUntil && alertCabin == cabin
                ? Flat(bounds.LocalToWorld(localShot) - position)
                : CabinDoorLook(cabin);
        if (look.sqrMagnitude < .01f) return;
        float speed = reacting ? HitReaction.TurnSpeed(profile.Reaction) : combat && Soldier ? Mathf.Max(380f, profile.TurnSpeed) : profile.TurnSpeed;
        float turn = speed * Time.fixedDeltaTime;
        Yaw = Mathf.MoveTowardsAngle(Yaw, Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg, turn);
        float pitchGoal = Mathf.Atan2(look.y, Flat(look).magnitude) * Mathf.Rad2Deg;
        Pitch = Mathf.MoveTowards(Pitch, Mathf.Clamp(pitchGoal, -75f, 75f), turn * .64f);
        if (combat) Attack(now, true);
    }
}

using System.Collections.Generic;
using System.Linq;
using Interactables;
using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using MapGeneration;
using Scp914;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly HashSet<Agent> knownCardThieves = new();
    private readonly Dictionary<Player, int> cardRevenge = new();
    private FacilityMap.Area? observed914;
    private float refineAgainAt;
    private int refinementCycles;
    private Player? refiningAlly;
    private float checkAllyAt, waitForAllyUntil, lastAllySeenAt;
    private bool triedExtraItem, experimentalRecipe;
    private ItemType lastInput;
    internal bool StealsRefinedCards { get; }
    internal bool AvailableToOperate914 => visibleEnemy == null && !Cries.Fleeing(Time.realtimeSinceStartup);
    internal bool RemembersCardThief(Agent other) => knownCardThieves.Contains(other);
    internal void ReactToCardTheft(Player thief, Agent? actor)
    {
        if (actor != null) knownCardThieves.Add(actor);
        if (Player.IsAlive && random.NextDouble() < .2f + .62f * profile.Boldness - .14f * profile.SelfPreservation)
            cardRevenge[thief] = thief.LifeId;
    }

    internal void ClearCardTheftMemory()
    {
        knownCardThieves.Clear();
        cardRevenge.Clear();
    }

    private bool WantsCardRevenge(Player target) =>
        target.IsAlive && cardRevenge.TryGetValue(target, out int life) && life == target.LifeId;

    private bool TryCardRevenge(float now)
    {
        if (Player.IsDisarmed || visibleEnemy is not { } target || !WantsCardRevenge(target)) return false;
        if (FindGun() != null) return TryCombat(now, allowFlight: false);
        return TryLoot(now, needAccess: false) || VisitKnownArmory(now);
    }

    internal float RefinedCardValue(Pickup pickup) =>
        LootScore(pickup, needAccess: true) + (pickup.Type == ItemType.KeycardO5 ? 40f : 0f);

    internal bool SeesRefinedCard(Pickup card) => SeesPickup(card);

    internal float RefinementPatience() => profile.Range(6f, 11f) + profile.Curiosity * 6f +
        (likesRefining ? 4f : 0f) + (Carries(DoorPermissionFlags.Checkpoints) ? 0f : 6f);

    internal bool AbandonsRefinement(float now) => evacuating || now < threatenUntil || Cries.Fleeing(now);

    internal float MachineInitiative() => profile.Intelligence + profile.Boldness + profile.Range(0f, .8f);

    internal void CollectedRefinedCard(ushort serial, float now)
    {
        if (Player.Items.Any(item => item.Serial == serial && item.Type == lastInput))
        {
            refineAgainAt = now + profile.Range(24f, 50f);
            return;
        }
        if (++refinementCycles < 5)
        {
            if (refinementCycles > 1 && cardGoal != CardGoal.Checkpoint &&
                random.NextDouble() > AgentFacilityDecision.ContinueRefiningChance(profile.Curiosity, likesRefining,
                    cardGoal == CardGoal.O5 && Player.Items.Any(item => item.Type == ItemType.KeycardFacilityManager)))
                cardGoal = CardGoal.Checkpoint;
            return;
        }
        refinementCycles = 0;
        refineAgainAt = now + 90f;
    }

    internal void EndCardRefinement(ushort target, float now, bool retry)
    {
        if (retry) refineAgainAt = Mathf.Max(refineAgainAt, now + profile.Range(42f, 72f));
        if (area?.Room.Name == RoomName.Lcz914)
        {
            lastSweep[area] = now;
            searchCorner = null;
            stalledPassage = null;
        }
        if (target == 0 || supplies is not { IsDestroyed: false } pickup || pickup.Serial != target) return;
        CancelSearch();
        supplies = null;
    }

    internal bool WantsCardRefinement(float now)
    {
        if (Player.IsDestroyed || !Player.IsAlive || !Player.IsHuman || Player.IsDisarmed ||
            Player.Room?.Name != RoomName.Lcz914 || now < refineAgainAt || AbandonsRefinement(now)) return false;
        RefreshCards();
        return !RefinementGoalMet() && CardToRefine() != null;
    }

    private bool TryUpgradeCard(float now)
    {
        if (area?.Room.Zone != FacilityZone.LightContainment || Player.IsDisarmed ||
            Scp914Controller.Singleton is not { } machine) return false;
        var group = Service.Refinement;
        var member = group.Find(this);
        if (AbandonsRefinement(now)) return false;
        if (member is { Done: true })
            return member.Collected && area.Room.Name == RoomName.Lcz914 && now >= refineAgainAt &&
                !RefinementGoalMet() && CardToRefine() != null &&
                WaitForRefinement(machine, member.Slot, input: true);
        if (member != null && group.IsActive(member) && area.Room.Name == RoomName.Lcz914)
            return WorkWithRefinementGroup(machine, member, now);

        if (area.Room.Name == RoomName.Lcz914) observed914 = area;
        if (observed914 == null && learnedZones.Contains(area.Room.Zone))
            observed914 = Service.Map.At(machine.IntakeChamber.position);
        var destination = observed914;
        if (destination == null || !KnowsRoom(destination) || now < refineAgainAt || RefinementGoalMet() || CardToRefine() == null)
        {
            if (member is { Done: false }) group.Finish(member, now, retry: false);
            return false;
        }

        if (area != destination)
        {
            if (member != null) return false;
            var adjacent = area.Exits.Find(e => KnowsPassage(e) && e.To == destination && !float.IsPositiveInfinity(Passable(e)));
            var next = adjacent ?? (likesRefining ? Service.Map.Route(area, destination, RememberedCost) : null);
            if (next == null || RecentlyFailed(next.Entrance, now)) return false;
            return FollowPassage(next, now, Intent.Objective, now < threatenUntil);
        }

        var joined = group.Join(this, now);
        if (!group.IsActive(joined))
            return WaitForTurn(machine, joined, now);
        return WorkWithRefinementGroup(machine, joined, now);
    }

    private bool WorkWithRefinementGroup(Scp914Controller machine, CardRefinementGroup.Member member, float now)
    {
        var group = Service.Refinement;
        if (group.Phase == CardRefinementGroup.Stage.Collecting)
        {
            bool input = !member.Processed && group.CheckIntake(now);
            if (group.SelectCard(member, now) is not { } target)
                return WaitForRefinement(machine, member.Slot, collect: true, input: input);
            if (supplies != target) CancelSearch();
            supplies = target;
            lastSeenSupply = target.Position;
            ignoredLoot.Remove(target.Serial);
            lootUntil = now + 2f;
            if (!TryLoot(now, needAccess: true, allowAlternative: false))
                return WaitForRefinement(machine, member.Slot, collect: true, input: input);
            return true;
        }

        if (machine.IsUpgrading) return WaitForRefinement(machine, member.Slot);
        if (group.Phase == CardRefinementGroup.Stage.Starting && group.Operator == this)
            return OperateRefiner(machine, member.Slot, now);
        if (group.Phase != CardRefinementGroup.Stage.Gathering || member.Submitted)
            return WaitForRefinement(machine, member.Slot);
        if (!group.CanEnterIntake(member, machine)) return WaitForTurn(machine, member, now);

        var card = CardToRefine();
        if (card == null || RefinementGoalMet())
        {
            group.Finish(member, now, retry: false);
            return false;
        }
        if (!TryIntakeSpot(machine, member.Slot, out var spot))
        {
            group.Finish(member, now, retry: true);
            return false;
        }
        Vector3 center = machine.IntakeChamber.position;
        Vector3 offset = Player.Position - center;
        Vector3 half = CardRefinementGroup.IntakeHalfSize(machine);
        if (Mathf.Abs(offset.x) > half.x * .8f || Mathf.Abs(offset.z) > half.z * .8f)
        {
            Set(Intent.Objective, FacilityMap.Floor(center, out var floor) ? floor : center, quiet: true);
            return true;
        }
        if (Flat(spot - Player.Position).sqrMagnitude > .3f || Mathf.Abs(spot.y - Player.Position.y) > 1.8f)
        {
            Set(Intent.Objective, spot, quiet: true);
            return true;
        }
        lastInput = card.Type;
        bool backup = cards.Exists(c => c != card && (c.Permissions & DoorPermissionFlags.Checkpoints) != 0);
        if (!card.Base.AllowDropping || Player.DropItem(card) is not { } dropped)
        {
            group.Finish(member, now, retry: true);
            return false;
        }
        experimentalRecipe = random.NextDouble() < AgentFacilityDecision.ExperimentChance(group.Solo, backup,
            profile.Curiosity, profile.SelfPreservation) && !Service.Scene.Any(CanSeeTarget);
        group.Submit(member, dropped, now);
        Journal?.Emit("npc.914_submit", new { item = lastInput.ToString(), dropped.Serial, experimentalRecipe, backup }, center);
        TryExtraItem();
        supplies = null;
        return WaitForRefinement(machine, member.Slot);
    }

    private bool OperateRefiner(Scp914Controller machine, int slot, float now)
    {
        if (!InteractableCollider.TryGetCollider(machine, (byte)Scp914InteractCode.ChangeMode, out var knob))
            return WaitForRefinement(machine, slot);
        bool readable = CanSeeControl(knob.transform.position);
        if (experimentalRecipe && (!Service.Refinement.Solo || Service.Scene.Any(CanSeeTarget))) experimentalRecipe = false;
        var setting = experimentalRecipe ? Scp914KnobSetting.VeryFine : Scp914KnobSetting.Fine;
        bool ready = readable && machine.KnobSetting == setting;
        var control = knob;
        if (ready && !InteractableCollider.TryGetCollider(machine, (byte)Scp914InteractCode.Activate, out control))
            return WaitForRefinement(machine, slot);
        if (!CanReach(control))
        {
            if (FindControlStand(control, now) is not { } stand) return WaitForRefinement(machine, slot);
            Set(Intent.Objective, stand, aim: ControlAim(control));
            return true;
        }
        Set(Intent.Objective, null, quiet: true, aim: ControlAim(control));
        if (readable && now >= nextObjectiveUse && FacingControl(control) && machine.RemainingCooldown <= 0f &&
            (!ready || !Service.Refinement.HasAgentInIntake(machine)))
        {
            if (!PressControl(control)) return true;
            Journal?.Emit("npc.914_control", new { activate = ready, desired = setting.ToString(), actual = machine.KnobSetting.ToString() }, control.transform.position);
            nextObjectiveUse = now + .4f;
            Service.RecordInteraction();
        }
        return true;
    }

    private Vector3 RefinerFront(Scp914Controller machine)
    {
        var center = (machine.IntakeChamber.position + machine.OutputChamber.position) * .5f;
        return Flat(area!.Center - center).normalized;
    }

    private bool WaitForRefinement(Scp914Controller machine, int slot, bool collect = false, bool input = false)
    {
        Vector3 output = input ? machine.IntakeChamber.position : machine.OutputChamber.position;
        Vector3 towardRoom = RefinerFront(machine);
        Vector3 sideways = Vector3.Cross(Vector3.up, towardRoom);
        Vector3 waiting = collect
            ? output + towardRoom * 1.15f + sideways * profile.Bias * .28f
            : output + towardRoom * (3.8f + slot / 2 * .7f) + sideways * (slot % 2 == 0 ? -.7f : .7f);
        Vector3 spot = FacilityMap.Floor(waiting, out var floor) && Service.Map.At(floor + Vector3.up) == area
            ? floor : Service.Map.Anchor(area!);
        Vector3 aim = new(output.x, spot.y + (collect ? .18f : .9f), output.z);
        Set(Intent.Objective, Flat(spot - Player.Position).sqrMagnitude < .36f ? null : spot, quiet: true, aim: aim);
        return true;
    }

    private bool WaitForTurn(Scp914Controller machine, CardRefinementGroup.Member member, float now)
    {
        if (now >= member.WaitUntil || AbandonsRefinement(now))
        {
            if (!member.Done) Service.Refinement.Finish(member, now, retry: true);
            return false;
        }
        var center = machine.IntakeChamber.position;
        var away = RefinerFront(machine);
        var side = Vector3.Cross(Vector3.up, away);
        var point = center + away * (5.2f + member.Slot / 2 * .7f) + side * (member.Slot % 2 == 0 ? 1f : -1f);
        var hold = FacilityMap.StandingFloor(point, out var floor) && Service.Map.At(floor + Vector3.up) == area &&
            !RecentlyFailed(floor, now) ? floor : Service.Map.Anchor(area!);
        Set(Intent.Objective, Flat(hold - Player.Position).sqrMagnitude < .35f ? null : hold,
            quiet: true, aim: center);
        return true;
    }

    private void TryExtraItem()
    {
        if (triedExtraItem || visibleEnemy != null || evacuating || FindGun() is not { } backup) return;
        triedExtraItem = true;
        if (random.NextDouble() > .08f + profile.Curiosity * .45f - profile.SelfPreservation * .1f) return;
        foreach (var item in Player.Items)
        {
            if (item.Serial == backup.Serial || !item.Base.AllowDropping ||
                item.Type is not (ItemType.SCP1509 or ItemType.GunCOM15 or ItemType.GunCOM18) || !CanLetGoOf(item)) continue;
            Player.DropItem(item);
            break;
        }
    }

    private bool TryWaitForRefiningPartner(float now)
    {
        if (area?.Room.Name != RoomName.Lcz914 || Player.IsDisarmed || visibleEnemy != null || evacuating ||
            now < threatenUntil || now < forgetAt || now < refineAgainAt || Cries.Fleeing(now) ||
            Scp914Controller.Singleton is not { } machine || !RefinementGoalMet() && CardToRefine() != null)
        {
            refiningAlly = null;
            return false;
        }
        Vector3 input = machine.IntakeChamber.position, output = machine.OutputChamber.position;
        if (refiningAlly == null)
        {
            if (now < checkAllyAt) return false;
            checkAllyAt = now + profile.Range(8f, 16f);
            Player? candidate = null;
            foreach (var ally in Service.Scene)
            {
                if (ally == Player || !ally.IsAlive || ally.Faction != Player.Faction || !CanSeeTarget(ally)) continue;
                if (Flat(ally.Position - input).sqrMagnitude > 9f && Flat(ally.Position - output).sqrMagnitude > 12f) continue;
                if (!machine.IsUpgrading && ally.CurrentItem is not KeycardItem && ally != partner) continue;
                candidate = ally;
                if (ally == partner) break;
            }
            if (candidate == null || random.NextDouble() >= AgentFacilityDecision.WatchPartnerChance(
                profile.Curiosity, profile.SelfPreservation, candidate == partner, machine.IsUpgrading)) return false;
            refiningAlly = candidate;
            waitForAllyUntil = now + profile.Range(6f, 12f) + (candidate == partner ? 8f : 0f);
            checkAllyAt = waitForAllyUntil + profile.Range(18f, 32f);
            lastAllySeenAt = now;
        }
        bool visible = CanSeeTarget(refiningAlly);
        if (visible) lastAllySeenAt = now;
        if (now >= waitForAllyUntil || now - lastAllySeenAt > 1.8f || visible &&
            Flat(refiningAlly.Position - input).sqrMagnitude > 25f && Flat(refiningAlly.Position - output).sqrMagnitude > 25f)
        {
            refiningAlly = null;
            return false;
        }
        if (!machine.IsUpgrading && Flat(Player.Position - input).sqrMagnitude < .49f) TryExtraItem();
        var point = visible ? AimPoint(refiningAlly) : output;
        Vector3? wait = Flat(Player.Position - input).sqrMagnitude < 4f ? Service.Map.Anchor(area) : null;
        Set(Intent.Support, wait, quiet: true, aim: point);
        return true;
    }

    private static bool TryIntakeSpot(Scp914Controller machine, int slot, out Vector3 floor)
    {
        Vector3 center = machine.IntakeChamber.position;
        Vector3 half = CardRefinementGroup.IntakeHalfSize(machine);
        float row = slot < 4 ? -.46f : .46f;
        float column = (slot % 4 - 1.5f) * .42f;
        var offset = half.x >= half.z
            ? new Vector3(column * half.x, 0, row * half.z)
            : new Vector3(row * half.x, 0, column * half.z);
        var point = center + offset;
        return FacilityMap.Floor(point, out floor);
    }

    private KeycardItem? CardToRefine()
    {
        KeycardItem? best = null;
        int bestScore = 0;
        bool cautious = profile.SelfPreservation + profile.Intelligence > 1f;
        foreach (var card in cards)
        {
            bool reusable = !card.Base.Customizable && card.Base.AllowDropping &&
                card.Type is not (ItemType.SurfaceAccessPass or ItemType.KeycardO5);
            if (!reusable) continue;
            bool expendable = AgentFacilityDecision.MayRefine(reusable, (card.Permissions & DoorPermissionFlags.ExitGates) != 0,
                (card.Permissions & DoorPermissionFlags.Checkpoints) != 0, cautious);
            int cycles = card.Type switch
            {
                ItemType.KeycardFacilityManager => 1,
                ItemType.KeycardResearchCoordinator or ItemType.KeycardZoneManager => 2,
                ItemType.KeycardScientist => 3,
                ItemType.KeycardJanitor => 4,
                _ => 0
            };
            int score = AgentFacilityDecision.RefinementPriority(cycles, cardGoal == CardGoal.O5, expendable, likesRefining);
            if (score <= bestScore) continue;
            bestScore = score;
            best = card;
        }
        return best;
    }

    private bool RefinementGoalMet() => cardGoal switch
    {
        CardGoal.O5 => cards.Exists(item => item.Type == ItemType.KeycardO5),
        CardGoal.Gate => Carries(DoorPermissionFlags.ExitGates),
        _ => Carries(DoorPermissionFlags.Checkpoints)
    };
}

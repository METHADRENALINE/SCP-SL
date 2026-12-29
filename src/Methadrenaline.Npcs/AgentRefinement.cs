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
    private readonly Dictionary<Agent, int> cardRevenge = new();
    private FacilityMap.Area? observed914;
    private float refineAgainAt;
    private int refinementCycles;
    internal bool StealsRefinedCards { get; }
    internal bool AvailableToOperate914 => visibleEnemy == null && !Cries.Fleeing(Time.realtimeSinceStartup);
    internal bool RemembersCardThief(Agent other) => knownCardThieves.Contains(other);
    internal void ReactToCardTheft(Agent thief)
    {
        knownCardThieves.Add(thief);
        if (Player.IsAlive && random.NextDouble() < .5) cardRevenge[thief] = thief.Player.LifeId;
    }

    internal void ClearCardTheftMemory()
    {
        knownCardThieves.Clear();
        cardRevenge.Clear();
    }

    private bool WantsCardRevenge(Player target) =>
        target.IsAlive && Service.Find(target.ReferenceHub) is { } thief &&
        cardRevenge.TryGetValue(thief, out int life) && life == target.LifeId;

    private bool TryCardRevenge(float now)
    {
        if (Player.IsDisarmed || visibleEnemy is not { } target || !WantsCardRevenge(target)) return false;
        if (FindGun() != null) return TryCombat(now, allowFlight: false);
        return TryLoot(now, needAccess: false) || VisitKnownArmory(now);
    }

    internal float RefinedCardValue(Pickup pickup) =>
        LootScore(pickup, needAccess: true) + (pickup.Type == ItemType.KeycardO5 ? 40f : 0f);

    internal void CollectedRefinedCard(float now)
    {
        if (++refinementCycles < 5) return;
        refinementCycles = 0;
        refineAgainAt = now + 90f;
    }

    internal void EndCardRefinement(ushort target, float now, bool retry)
    {
        if (retry) refineAgainAt = Mathf.Max(refineAgainAt, now + 10f);
        if (target == 0 || supplies is not { IsDestroyed: false } pickup || pickup.Serial != target) return;
        CancelSearch();
        supplies = null;
    }

    internal bool WantsCardRefinement(float now)
    {
        if (Player.IsDestroyed || !Player.IsAlive || !Player.IsHuman || Player.IsDisarmed ||
            Player.Room?.Zone != FacilityZone.LightContainment || now < refineAgainAt) return false;
        RefreshCards();
        return !RefinementGoalMet() && CardToRefine() != null;
    }

    private bool TryUpgradeCard(float now)
    {
        if (area?.Room.Zone != FacilityZone.LightContainment || Player.IsDisarmed ||
            Scp914Controller.Singleton is not { } machine) return false;
        var group = Service.Refinement;
        var member = group.Find(this);
        if (member is { Done: false } && group.IsActive(member) && area.Room.Name == RoomName.Lcz914)
            return WorkWithRefinementGroup(machine, member, now);

        if (area.Room.Name == RoomName.Lcz914) observed914 = area;
        else if (observed914 == null)
        {
            foreach (var exit in area.Exits)
            {
                if (exit.To.Room.Name != RoomName.Lcz914 || !CanSeeControl(exit.Across(-.6f) + Vector3.up)) continue;
                observed914 = exit.To;
                break;
            }
        }
        if (observed914 == null && learnedZones.Contains(area.Room.Zone))
            observed914 = Service.Map.At(machine.IntakeChamber.position);
        var destination = observed914;
        if (destination == null || now < refineAgainAt || RefinementGoalMet() || CardToRefine() == null)
        {
            if (member is { Done: false }) group.Finish(member, now, retry: false);
            return false;
        }

        if (area != destination)
        {
            if (member != null && (!group.IsActive(member) || member.Done))
            {
                group.Join(this, now);
                return WaitForTurn(machine, destination, member.Slot);
            }
            bool adjacent = area.Exits.Exists(e => e.To == destination && !float.IsPositiveInfinity(Passable(e)));
            if (RecentlyFailed(machine.IntakeChamber.position, now) ||
                !adjacent && (!likesRefining || Service.Map.Route(area, destination, RememberedCost) == null)) return false;
            if (adjacent || member != null)
            {
                var joinedAway = group.Join(this, now);
                if (!group.IsActive(joinedAway) || joinedAway.Done)
                    return WaitForTurn(machine, destination, joinedAway.Slot);
            }
            Set(Intent.Objective, machine.IntakeChamber.position);
            return true;
        }

        var joined = group.Join(this, now);
        if (!group.IsActive(joined) || joined.Done)
            return WaitForTurn(machine, destination, joined.Slot);
        return WorkWithRefinementGroup(machine, joined, now);
    }

    private bool WorkWithRefinementGroup(Scp914Controller machine, CardRefinementGroup.Member member, float now)
    {
        var group = Service.Refinement;
        if (group.Phase == CardRefinementGroup.Stage.Collecting)
        {
            if (group.SelectCard(member) is not { } target) return WaitForRefinement(machine, member.Slot);
            if (supplies != target) CancelSearch();
            supplies = target;
            lastSeenSupply = target.Position;
            ignoredLoot.Remove(target.Serial);
            lootUntil = now + 2f;
            if (!TryLoot(now, needAccess: true, allowAlternative: false)) return WaitForRefinement(machine, member.Slot);
            return true;
        }

        if (machine.IsUpgrading) return WaitForRefinement(machine, member.Slot);
        if (group.Phase == CardRefinementGroup.Stage.Starting && group.Operator == this)
            return OperateRefiner(machine, member.Slot, now);
        if (group.Phase != CardRefinementGroup.Stage.Gathering || member.Submitted)
            return WaitForRefinement(machine, member.Slot);
        if (!group.CanEnterIntake(member, machine)) return WaitForTurn(machine, area!, member.Slot, stepOutside: false);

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
            // Enter through the middle before spreading out across the chamber.
            Set(Intent.Objective, FacilityMap.Floor(center, out var floor) ? floor : center, quiet: true);
            return true;
        }
        if (Flat(spot - Player.Position).sqrMagnitude > .15f || Mathf.Abs(spot.y - Player.Position.y) > 1.8f)
        {
            Set(Intent.Objective, spot, quiet: true);
            return true;
        }
        if (Player.DropItem(card) is not { } dropped) return WaitForRefinement(machine, member.Slot);
        dropped.Position = spot + Vector3.up * .08f;
        if (dropped.Rigidbody is { } body)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }
        group.Submit(member, dropped, now);
        supplies = null;
        return WaitForRefinement(machine, member.Slot);
    }

    private bool OperateRefiner(Scp914Controller machine, int slot, float now)
    {
        bool fine = machine.KnobSetting == Scp914KnobSetting.Fine;
        if (!InteractableCollider.TryGetCollider(machine, fine ? (byte)1 : (byte)0, out var control))
            return WaitForRefinement(machine, slot);
        if (!CanReach(control))
        {
            if (FindControlStand(control, now) is not { } stand) return WaitForRefinement(machine, slot);
            Set(Intent.Objective, stand, aim: control.transform.position);
            return true;
        }
        Set(Intent.Objective, null, quiet: true, aim: control.transform.position);
        if (now >= nextObjectiveUse && machine.RemainingCooldown <= 0f &&
            (!fine || !Service.Refinement.HasAgentInIntake(machine)))
        {
            machine.ServerInteract(Player.ReferenceHub, fine ? (byte)1 : (byte)0);
            nextObjectiveUse = now + .4f;
            Service.RecordInteraction();
        }
        return true;
    }

    private bool WaitForRefinement(Scp914Controller machine, int slot)
    {
        Vector3 output = machine.OutputChamber.position;
        Vector3 towardRoom = Flat(area!.Center - output).normalized;
        Vector3 sideways = Vector3.Cross(Vector3.up, towardRoom);
        Vector3 waiting = output + towardRoom * (2.1f + (slot / 2) * .65f) + sideways * ((slot % 2 == 0 ? -1 : 1) * .65f);
        Vector3 spot = FacilityMap.Floor(waiting, out var floor) && Service.Map.At(floor + Vector3.up) == area
            ? floor : Service.Map.Anchor(area);
        Set(Intent.Objective, Flat(spot - Player.Position).sqrMagnitude < .36f ? null : spot, quiet: true, aim: output);
        return true;
    }

    private bool WaitForTurn(Scp914Controller machine, FacilityMap.Area room, int slot, bool stepOutside = true)
    {
        var current = area!;
        var exit = current.Exits.Where(edge => current == room
                ? edge.To != room && edge.Lift == null
                : edge.To == room)
            .Where(edge => !float.IsPositiveInfinity(Passable(edge)))
            .OrderBy(edge => (edge.Entrance - Player.Position).sqrMagnitude).FirstOrDefault();
        if (exit == null) return WaitForRefinement(machine, slot);

        Vector3 through = Flat(exit.Across(1) - exit.Entrance).normalized;
        Vector3 offset = Vector3.Cross(Vector3.up, through) * ((slot % 2 == 0 ? -.8f : .8f) + (slot / 4) * .3f);
        float depth = 1.8f + (slot / 2) * .55f;
        Vector3 at = exit.Across(current == room && stepOutside ? depth : -depth) + offset;
        Vector3 hold = FacilityMap.Floor(at, out var floor) ? floor : exit.Across(-1.4f);
        Set(Intent.Objective, Flat(hold - Player.Position).sqrMagnitude < .35f ? null : hold,
            quiet: true, aim: exit.Entrance);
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

    private KeycardItem? CardToRefine() => cards.FirstOrDefault(item =>
        !item.Base.Customizable && item.Type is not (ItemType.SurfaceAccessPass or ItemType.KeycardO5));

    private bool RefinementGoalMet() => cardGoal switch
    {
        CardGoal.O5 => cards.Exists(item => item.Type == ItemType.KeycardO5),
        CardGoal.Gate => Carries(DoorPermissionFlags.ExitGates),
        _ => Carries(DoorPermissionFlags.Checkpoints)
    };
}

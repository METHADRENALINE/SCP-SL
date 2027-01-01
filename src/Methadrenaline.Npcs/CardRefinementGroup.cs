using System;
using System.Collections.Generic;
using System.Linq;
using InventorySystem.Items.Pickups;
using LabApi.Features.Wrappers;
using MapGeneration;
using Scp914;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed class CardRefinementGroup
{
    internal enum Stage { Gathering, Starting, Processing, Collecting }

    internal sealed class Member(Agent agent, int slot, float now)
    {
        internal readonly Agent Agent = agent;
        internal readonly int Slot = slot;
        internal readonly float WaitUntil = now + agent.RefinementPatience();
        internal readonly float Initiative = agent.MachineInitiative();
        internal ItemPickupBase? Source;
        internal ItemPickupBase? ExtraSource;
        internal Pickup? ExtraOutput;
        internal Pickup? Output;
        internal bool IsCard;
        internal ushort Serial;
        internal ushort Target;
        internal bool Submitted;
        internal bool ConsideredEarlyStart, EnteringCycle;
        internal float StartBy;
        internal bool Processed;
        internal bool Done;
        internal bool Collected;
        internal int Witnesses;
        internal readonly float[] NoticedUntil = new float[MaximumMembers];
        internal readonly Vector3[] NoticedPosition = new Vector3[MaximumMembers];

        internal void Track(Pickup? pickup)
        {
            Output = pickup;
            Serial = pickup?.Serial ?? 0;
        }
    }

    internal const int MaximumMembers = 8;
    private sealed class Batch
    {
        internal readonly Dictionary<Agent, Member> Members = new(MaximumMembers);
    }

    private Batch active = new();
    private readonly Queue<Batch> waiting = new();
    private Batch? recruiting;
    private readonly Dictionary<Agent, Member> queued = new();
    private Dictionary<Agent, Member> Members => active.Members;
    private readonly HashSet<Agent> attemptedOperators = new();
    private float deadline, operatorUntil, inspectInputAt;

    internal Stage Phase { get; private set; }
    internal Agent? Operator { get; private set; }
    internal bool HasMembers => Members.Count > 0;
    internal bool Solo => Members.Count == 1;

    internal Member? Find(Agent agent) => Members.TryGetValue(agent, out var member) ? member :
        queued.TryGetValue(agent, out var waitingMember) ? waitingMember : null;
    internal bool IsActive(Member member) => Members.TryGetValue(member.Agent, out var activeMember) && activeMember == member;
    internal bool Collecting(Agent agent) => Phase == Stage.Collecting && Find(agent) is { Done: false } member && IsActive(member);
    internal bool CheckIntake(float now) => now >= inspectInputAt;

    internal Member Join(Agent agent, float now)
    {
        if (Find(agent) is { } member) return member;
        if (waiting.Count == 0 && Phase == Stage.Gathering && Members.Count < MaximumMembers &&
            (Members.Count == 0 || deadline - now > 3f && !Members.Values.Any(m => m.EnteringCycle)))
        {
            if (Members.Count == 0) deadline = now + 18f;
            return Add(active, agent, now);
        }
        if (recruiting == null || recruiting.Members.Count == MaximumMembers)
        {
            recruiting = new Batch();
            waiting.Enqueue(recruiting);
        }
        return queued[agent] = Add(recruiting, agent, now);
    }

    private static Member Add(Batch batch, Agent agent, float now) =>
        batch.Members[agent] = new Member(agent, batch.Members.Count, now);

    internal void Submit(Member member, Pickup item, float now)
    {
        member.Source = item.Base;
        member.IsCard = UsefulLoot.IsCard(item.Type);
        member.Submitted = true;
        member.Track(item);
        foreach (var witness in Members.Values)
            if (witness == member || !witness.Done && witness.Agent.CanSeeTarget(member.Agent.Player))
                member.Witnesses |= 1 << witness.Slot;
        deadline = Mathf.Min(deadline, now + 8f);
    }

    internal static Vector3 IntakeHalfSize(Scp914Controller machine)
    {
        Vector3 half = machine.IntakeChamber.rotation * machine.ChamberSize / 2f;
        return new Vector3(Mathf.Abs(half.z), Mathf.Abs(half.y), Mathf.Abs(half.x));
    }

    internal bool HasAgentInIntake(Scp914Controller machine)
    {
        var half = IntakeHalfSize(machine);
        var center = machine.IntakeChamber.position;
        return Members.Keys.Concat(queued.Keys).Any(agent =>
        {
            if (!agent.Player.IsAlive) return false;
            var delta = agent.Player.Position - center;
            return Mathf.Abs(delta.x) <= half.x && Mathf.Abs(delta.y) <= half.y && Mathf.Abs(delta.z) <= half.z;
        });
    }

    internal bool CanEnterIntake(Member member, Scp914Controller machine)
    {
        Vector3 center = machine.IntakeChamber.position;
        Vector3 half = IntakeHalfSize(machine);
        bool Inside(Agent actor)
        {
            Vector3 offset = actor.Player.Position - center;
            return Mathf.Abs(offset.x) <= half.x && Mathf.Abs(offset.y) <= half.y && Mathf.Abs(offset.z) <= half.z;
        }
        if (Inside(member.Agent)) return true;
        int ahead = Members.Values.Count(other => other != member && !other.Done && other.Agent.Player.IsAlive &&
            (Inside(other.Agent) || !other.Submitted && other.Slot < member.Slot && other.Agent.Player.Room?.Name == RoomName.Lcz914));
        return ahead < 3;
    }

    private void CheckMember(Member member, float now, bool waitingForTurn)
    {
        if (member.Done) return;
        var player = member.Agent.Player;
        if (player.IsDestroyed || !player.IsAlive || player.IsDisarmed || player.Room?.Name != RoomName.Lcz914 ||
            waitingForTurn && now >= member.WaitUntil || !member.Submitted && member.Agent.AbandonsRefinement(now))
            Finish(member, now, retry: true);
    }

    internal void Tick(Scp914Controller machine, float now)
    {
        if (Members.Count == 0 && waiting.Count == 0) return;
        foreach (var member in Members.Values) CheckMember(member, now, false);
        foreach (var member in queued.Values) CheckMember(member, now, true);
        if (Members.Values.All(member => member.Done))
        {
            NextBatch(now);
            return;
        }

        if (machine.IsUpgrading && (Phase is Stage.Gathering or Stage.Starting) && Members.Values.Any(m => m.Submitted && !m.Done))
        {
            foreach (var member in Members.Values.Where(m => !m.Submitted && !m.Done))
                Finish(member, now, retry: false);
            Phase = Stage.Processing;
            Operator = null;
        }

        switch (Phase)
        {
            case Stage.Gathering:
                if (machine.IsUpgrading && now < deadline) return;
                if (now < deadline && Members.Values.Any(m => !m.Done && !m.Submitted)) return;
                foreach (var member in Members.Values.Where(m => !m.Submitted && !m.Done))
                    Finish(member, now, retry: true);
                Phase = Stage.Starting;
                deadline = now + 16f;
                break;
            case Stage.Starting:
                if (now >= deadline) BeginCollection(now);
                break;
            case Stage.Processing:
                if (!machine.IsUpgrading) BeginCollection(now);
                break;
            case Stage.Collecting:
                if (now >= deadline)
                {
                    foreach (var member in Members.Values.Where(m => !m.Done)) Finish(member, now, retry: true);
                    NextBatch(now);
                }
                break;
        }

        if (Phase != Stage.Starting) return;
        if (Operator is { } current && (now >= operatorUntil || !current.AvailableToOperate914 || Find(current) is not { Done: false }))
        {
            attemptedOperators.Add(current);
            Operator = null;
        }
        if (Operator != null) return;
        Operator = Members.Values.Where(m => m is { Submitted: true, Done: false } &&
                m.Agent.AvailableToOperate914 && !attemptedOperators.Contains(m.Agent))
            .OrderBy(m => (m.Agent.Player.Position - machine.transform.position).magnitude - m.Initiative * 2f -
                (Members.Keys.Any(peer => m.Agent.RemembersCardThief(peer) && m.Agent.CanSeeTarget(peer.Player)) ? 2f : 0f))
            .Select(m => m.Agent).FirstOrDefault();
        operatorUntil = now + 9f;
    }

    private void NextBatch(float now)
    {
        active = new Batch();
        while (waiting.Count > 0)
        {
            Batch next = waiting.Dequeue();
            if (next == recruiting) recruiting = null;
            foreach (var member in next.Members.Values)
            {
                queued.Remove(member.Agent);
                if (!member.Done && now < member.WaitUntil && member.Agent.WantsRefinement(now)) Add(active, member.Agent, now);
            }
            if (Members.Count > 0) break;
        }
        attemptedOperators.Clear();
        Phase = Stage.Gathering;
        Operator = null;
        deadline = now + 18f;
    }

    private void BeginCollection(float now)
    {
        inspectInputAt = Phase == Stage.Processing ? now + 9f : now;
        Phase = Stage.Collecting;
        Operator = null;
        deadline = now + 16f;
    }

    internal void Upgraded(Scp914Result result, Scp914KnobSetting _)
    {
        if (ReferenceEquals(result.SourcePickup, null)) return;
        var member = Members.Values.FirstOrDefault(m => m.Submitted && !m.Done &&
            (ReferenceEquals(m.Source, result.SourcePickup) || ReferenceEquals(m.ExtraSource, result.SourcePickup)));
        if (member == null) return;
        var output = result.ResultingPickups?.Where(p => p && UsefulLoot.Category(p.Info.ItemId) != ItemCategory.Ammo)
            .Select(Pickup.Get).FirstOrDefault();
        if (ReferenceEquals(member.ExtraSource, result.SourcePickup))
        {
            member.ExtraOutput = output;
            return;
        }
        member.Processed = true;
        member.Track(output);
    }

    internal Pickup? SelectOutput(Member member, float now)
    {
        if (member.Done || Phase != Stage.Collecting) return null;
        Pickup? own = null;
        float best = float.NegativeInfinity;
        foreach (var other in Members.Values)
        {
            if (other != member && (!member.IsCard || !other.IsCard)) continue;
            bool witness = (other.Witnesses & 1 << member.Slot) != 0;
            if (other.Done || !witness && !member.Agent.StealsRefinedCards ||
                other.Output is not { IsDestroyed: false, IsSpawned: true } item || !member.Agent.SeesRefinedItem(item)) continue;
            if (witness)
            {
                other.NoticedUntil[member.Slot] = now + 1.5f;
                other.NoticedPosition[member.Slot] = item.Position;
            }
            if (other != member && (!member.Agent.StealsRefinedCards || !other.Processed) ||
                item.IsLocked || item.IsInUse && item.Serial != member.Target) continue;
            float value = other.IsCard ? member.Agent.RefinedCardValue(item) : 1f;
            if (other == member) value += .1f;
            else if (value <= 0f) continue;
            if (value <= best) continue;
            own = item;
            best = value;
        }
        member.Target = own?.Serial ?? 0;
        return own;
    }

    private Member? OwnerOf(ushort serial) => serial == 0 ? null : Members.Values.FirstOrDefault(m => !m.Done && m.Serial == serial);

    internal bool AllowsLoot(Agent agent, Pickup item) =>
        !HasMembers || OwnerOf(item.Serial) == null ||
        Phase == Stage.Collecting && Members.TryGetValue(agent, out var member) && !member.Done && member.Target == item.Serial;

    internal void PickedUp(Player player, Agent? agent, ushort serial, float now)
    {
        if (OwnerOf(serial) is not { } owner) return;
        owner.Track(null);
        if (player != owner.Agent.Player && owner.IsCard)
        {
            bool ownerWitnessed = false;
            foreach (var member in Members.Values)
            {
                if (member.Done || member.Agent == agent ||
                    !AgentFacilityDecision.WitnessedTheft(owner.Witnesses, member.Slot, owner.NoticedUntil[member.Slot] >= now,
                        member.Agent.CanSeeTarget(player), member.Agent.CanInspect(owner.NoticedPosition[member.Slot] + Vector3.up * .1f, 9f))) continue;
                member.Agent.ReactToCardTheft(player, agent);
                if (member == owner) ownerWitnessed = true;
            }
            if (ownerWitnessed) Finish(owner, now, retry: true);
        }
        if (agent != null && Members.TryGetValue(agent, out var recipient) && !recipient.Done &&
            (recipient == owner || recipient.Target == serial))
        {
            recipient.Collected = owner.Processed;
            if (recipient.Collected) agent.CollectedRefinement(recipient, serial, now);
            Finish(recipient, now, retry: !recipient.Collected);
        }
    }

    internal void Finish(Member member, float now, bool retry)
    {
        member.Done = true;
        member.Agent.EndRefinement(member.Target, now, retry);
        member.Target = 0;
    }

    internal void Reset()
    {
        active = new Batch();
        waiting.Clear();
        queued.Clear();
        recruiting = null;
        attemptedOperators.Clear();
        Phase = Stage.Gathering;
        Operator = null;
    }
}

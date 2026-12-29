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

    internal sealed class Member(Agent agent, int slot)
    {
        internal readonly Agent Agent = agent;
        internal readonly int Slot = slot;
        internal ItemPickupBase? Source;
        internal Pickup? Card;
        internal ushort Serial;
        internal ushort Target;
        internal bool Submitted;
        internal bool Processed;
        internal bool Done;
        internal bool Collected;

        internal void Track(Pickup? pickup)
        {
            Card = pickup;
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
    private float deadline, operatorUntil;
    private bool acceptsNewMembers = true;

    internal Stage Phase { get; private set; }
    internal Agent? Operator { get; private set; }

    internal Member? Find(Agent agent) => Members.TryGetValue(agent, out var member) ? member :
        queued.TryGetValue(agent, out var waitingMember) ? waitingMember : null;
    internal bool IsActive(Member member) => Members.TryGetValue(member.Agent, out var activeMember) && activeMember == member;
    internal bool Collecting(Agent agent) => Phase == Stage.Collecting && Find(agent) is { Done: false } member && IsActive(member);

    internal Member Join(Agent agent, float now)
    {
        if (Find(agent) is { } member)
        {
            if (!IsActive(member)) member.Done = false;
            return member;
        }
        if (acceptsNewMembers && waiting.Count == 0 && Phase == Stage.Gathering && Members.Count < MaximumMembers)
        {
            if (Members.Count == 0) deadline = now + 28f;
            return Add(active, agent);
        }
        if (recruiting == null || recruiting.Members.Count == MaximumMembers)
        {
            recruiting = new Batch();
            waiting.Enqueue(recruiting);
        }
        return queued[agent] = Add(recruiting, agent);
    }

    private static Member Add(Batch batch, Agent agent) =>
        batch.Members[agent] = new Member(agent, batch.Members.Count);

    internal void Submit(Member member, Pickup card, float now)
    {
        member.Source = card.Base;
        member.Submitted = true;
        member.Track(card);
        deadline = Mathf.Max(deadline, now + 8f);
    }

    internal static Vector3 IntakeHalfSize(Scp914Controller machine)
    {
        // The game processes an axis-aligned box even when the room is rotated.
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

    internal void Tick(Scp914Controller machine, float now)
    {
        if (Members.Count == 0 && waiting.Count == 0) return;
        foreach (var member in Members.Values)
        {
            if (member.Done) continue;
            var player = member.Agent.Player;
            if (player.IsDestroyed || !player.IsAlive || player.IsDisarmed)
            {
                Finish(member, now, retry: true);
                continue;
            }
            var room = player.Room;
            bool walkingToIntake = Phase == Stage.Gathering && !member.Submitted && room?.Zone == FacilityZone.LightContainment;
            if (!walkingToIntake && room?.Name != RoomName.Lcz914) Finish(member, now, retry: true);
        }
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
                if (machine.IsUpgrading)
                {
                    deadline = now + 28f;
                    return;
                }
                if (now < deadline && Members.Values.Any(m => !m.Done && !m.Submitted)) return;
                foreach (var member in Members.Values.Where(m => !m.Submitted && !m.Done))
                    Finish(member, now, retry: true);
                Phase = Stage.Starting;
                deadline = now + 20f;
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
            .OrderBy(m => Members.Keys.Count(peer => peer.RemembersCardThief(m.Agent)))
            .ThenBy(m => (m.Agent.Player.Position - machine.transform.position).sqrMagnitude)
            .Select(m => m.Agent).FirstOrDefault();
        operatorUntil = now + 9f;
    }

    private void NextBatch(float now)
    {
        var returning = new Batch();
        foreach (var member in Members.Values)
            if (member.Collected && member.Agent.WantsCardRefinement(now))
                queued[member.Agent] = Add(returning, member.Agent);
        if (returning.Members.Count > 0)
        {
            waiting.Enqueue(returning);
            recruiting = null;
        }

        active = new Batch();
        acceptsNewMembers = true;
        while (waiting.Count > 0)
        {
            Batch next = waiting.Dequeue();
            if (next == recruiting) recruiting = null;
            foreach (var member in next.Members.Values)
            {
                queued.Remove(member.Agent);
                if (!member.Done && member.Agent.WantsCardRefinement(now)) Add(active, member.Agent);
            }
            if (Members.Count > 0)
            {
                acceptsNewMembers = false;
                break;
            }
        }
        attemptedOperators.Clear();
        Phase = Stage.Gathering;
        Operator = null;
        deadline = now + 28f;
    }

    private void BeginCollection(float now)
    {
        Phase = Stage.Collecting;
        Operator = null;
        deadline = now + 16f;
    }

    internal void Upgraded(Scp914Result result, Scp914KnobSetting _)
    {
        if (ReferenceEquals(result.SourcePickup, null)) return;
        var member = Members.Values.FirstOrDefault(m => m.Submitted && !m.Done && ReferenceEquals(m.Source, result.SourcePickup));
        if (member == null) return;
        member.Processed = true;
        member.Track(result.ResultingPickups?.Where(p => p && UsefulLoot.IsCard(p.Info.ItemId)).Select(Pickup.Get).FirstOrDefault());
    }

    internal Pickup? SelectCard(Member member)
    {
        if (member.Done || Phase != Stage.Collecting) return null;
        var own = Available(member.Card, member.Target);
        if (member.Agent.StealsRefinedCards)
        {
            float best = own == null ? 0f : member.Agent.RefinedCardValue(own);
            foreach (var other in Members.Values)
            {
                if (other == member || other.Done || !other.Processed ||
                    Available(other.Card, member.Target) is not { } offered) continue;
                float value = member.Agent.RefinedCardValue(offered);
                if (value <= best) continue;
                own = offered;
                best = value;
            }
        }
        member.Target = own?.Serial ?? 0;
        return own;
    }

    private static Pickup? Available(Pickup? card, ushort previousTarget) =>
        card is { IsDestroyed: false, IsSpawned: true, IsLocked: false } && (!card.IsInUse || card.Serial == previousTarget)
            ? card : null;

    private Member? OwnerOf(ushort serial) => serial == 0 ? null : Members.Values.FirstOrDefault(m => !m.Done && m.Serial == serial);

    internal bool AllowsLoot(Agent agent, Pickup card) =>
        !UsefulLoot.IsCard(card.Type) || OwnerOf(card.Serial) == null ||
        Phase == Stage.Collecting && Members.TryGetValue(agent, out var member) && !member.Done && member.Target == card.Serial;

    internal void PickedUp(Agent? agent, ushort serial, float now)
    {
        if (OwnerOf(serial) is not { } owner) return;
        owner.Track(null);
        if (agent != owner.Agent && agent != null && Members.TryGetValue(agent, out var thief))
        {
            foreach (var member in Members.Values)
                if (member != thief) member.Agent.ReactToCardTheft(agent);
            agent.CollectedRefinedCard(now);
            thief.Collected = true;
            Finish(thief, now, retry: false);
        }
        if (agent == owner.Agent)
        {
            agent.CollectedRefinedCard(now);
            owner.Collected = true;
            Finish(owner, now, retry: false);
        }
    }

    internal void Finish(Member member, float now, bool retry)
    {
        member.Done = true;
        member.Agent.EndCardRefinement(member.Target, now, retry);
        member.Target = 0;
    }

    internal void Reset()
    {
        active = new Batch();
        waiting.Clear();
        queued.Clear();
        recruiting = null;
        acceptsNewMembers = true;
        attemptedOperators.Clear();
        Phase = Stage.Gathering;
        Operator = null;
    }
}

using System;
using System.Collections.Generic;
using LabApi.Features.Wrappers;
using MapGeneration;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private TraceState? traceState;
    private TraceState? Journal => NpcObserver.Listening ? traceState ??= new TraceState(this) : null;

    internal void TraceDecision(float now)
    {
        if (!NpcObserver.Listening) return;
        try { Journal?.Decision(now); }
        catch (Exception error) { NpcObserver.Emit(Player, "npc.error", null, null, new { stage = "trace", exception = error.GetType().Name }); }
    }

    private sealed class TraceState(Agent a)
    {
        private Player? seen;
        private Vector3 lastSeen;
        private readonly HashSet<ushort> supplies = new();
        private readonly Dictionary<ushort, float> perkScores = new();

        internal void Enter(FacilityMap.Area here, FacilityMap.Area? previous)
        {
            supplies.Clear();
            perkScores.Clear();
            Emit("npc.enter", new
            {
                area = here.Index, previous = previous?.Index, room = here.Room.Name.ToString(),
                zone = here.Room.Zone.ToString(), anchor = Point(here.Room.transform.position), known = a.visited.ContainsKey(here)
            }, here.Center);
        }

        internal void Supply(Pickup pickup, Supply kind)
        {
            if (supplies.Add(pickup.Serial))
                Emit("npc.supply", new { area = a.area?.Index, category = kind.ToString(), item = pickup.Type.ToString(), pickup.Serial }, pickup.Position);
        }

        internal void Perk(ushort serial, string perk, PerkTier tier, int free, bool useful, float score)
        {
            if (perkScores.TryGetValue(serial, out var previous) && previous == score) return;
            perkScores[serial] = score;
            Emit("npc.perk", new { serial, perk, tier = tier.ToString(), free, useful, score, selective = a.perkPreference?.Selective });
        }

        private (Intent, string, Player?, FacilityMap.Area?, FacilityMap.Passage?, bool, bool, bool, bool, bool)? decision;
        private (int, int, int, int, int, bool, bool, bool, bool, bool, CryResponse, bool, bool, bool?)? memory;
        private (CardRefinementGroup.Stage, Agent?, int, bool, bool, bool, ushort, ushort, bool, bool)? refining;
        private Vector3? goal;
        private float refresh, movingGoal, nextRoute;
        private FacilityMap.Area? origin;
        private FacilityMap.Passage? choice;
        private readonly List<(FacilityMap.Passage First, int Destination, bool Known, int Steps, float Score, int Rank, bool Reverse)> options = new(4);

        internal void Emit(string kind, object? data, Vector3? point = null, Player? target = null) =>
            NpcObserver.Emit(a.Player, kind, target, point, data);

        internal void Decision(float now)
        {
            if (!decision.HasValue)
            {
                var p = a.profile;
                Emit("npc.profile", new
                {
                    a.UnitNumber, role = a.Player.Role.ToString(), p.Boldness, p.Curiosity, p.Reaction, p.AimError, p.Bias,
                    p.Intelligence, p.SelfPreservation, p.Hearing, p.Recognition, a.prefersDetention, a.strandsPrisoner, a.StealsRefinedCards,
                    a.seeksWeapon, a.likesRefining, a.fightsRivalCivilians, a.willArmWarhead, a.tunesWeapons,
                    a.jumpsRailings, a.alternateGate, a.closesGates, patrol = a.patrolZone.ToString(), card = a.cardGoal.ToString()
                });
            }
            var knowledge = (a.visited.Count, a.identified.Count, a.recognized.Count, a.learnedZones.Count, a.sightings.Count,
                a.sawComputer, a.sawLever, a.sawPanel, a.observed914 != null, a.learnedReprisals, a.Cries.Response,
                a.Cries.Remembered, a.Cries.Careful, a.perkPreference?.Selective);
            if (knowledge != memory)
            {
                memory = knowledge;
                Emit("npc.memory", new
                {
                    visited = a.visited.Count, passages = a.identified.Count, rooms = a.recognized.Count,
                    zones = a.learnedZones.Count, supplies = a.sightings.Count, a.sawComputer, a.sawLever, a.sawPanel,
                    machine = a.observed914?.Index, a.learnedReprisals, cry = a.Cries.Response.ToString(),
                    a.Cries.Remembered, a.Cries.Careful, selectivePerks = a.perkPreference?.Selective
                });
            }
            Refinement();
            var target = a.visibleEnemy ?? (a.decision switch
            {
                nameof(TryFollow) => a.partner,
                nameof(FollowCaptor) => a.boundTo,
                nameof(TryPerkAid) => a.patient,
                _ => null
            });
            float stalled = a.stuckSince > 0 && a.Goal.HasValue && !a.ridingLift ? Math.Max(0, now - a.stuckSince) : 0;
            var current = (a.Intent, a.decision, target, a.area, a.passage, a.walking, a.crossing, a.ridingLift, a.evacuating, stalled >= .7f);
            if (current == decision && now < refresh && a.Goal.HasValue == goal.HasValue &&
                (!goal.HasValue || now < movingGoal || (goal.Value - a.Goal.GetValueOrDefault()).sqrMagnitude < 4f)) return;
            decision = current;
            goal = a.Goal;
            movingGoal = now + 1;
            refresh = now + 5;
            Emit("npc.decision", new
            {
                intent = a.Intent.ToString(), reason = a.decision, area = a.area?.Index, next = a.passage?.To.Index,
                zone = a.travel != null ? a.travelZone.ToString() : null, a.walking, a.crossing, a.ridingLift, a.evacuating,
                a.sprint, a.stealth, a.approachLocked, stalled, steering = a.walking ? Point(a.steeringGoal) : null,
                aim = a.keepAim ? Point(a.lookGoal) : null, alert = now < a.alertUntil,
                recalled = now < a.forgetAt && seen == null ? Point(a.memory) : null
            }, goal, target);
        }

        internal void Contact(Player? target, Vector3 position, float now, string cue)
        {
            if (seen != target)
            {
                if (seen != null) Emit("npc.contact_lost", new { cue }, lastSeen, seen);
                seen = target;
                if (seen != null)
                    Emit("npc.contact", new { cue, reactIn = Math.Max(0, a.observationStart - now) }, position, seen);
            }
            if (seen != null) lastSeen = position;
        }

        private static float[] Point(Vector3 p) => new[] { p.x, p.y, p.z };

        private void Refinement()
        {
            var group = a.Service.Refinement;
            if (group.Find(a) is not { } m)
            {
                if (refining.HasValue) Emit("npc.914", new { phase = "Left", a.refinementCycles });
                refining = null;
                return;
            }
            bool active = group.IsActive(m);
            var state = (group.Phase, group.Operator, m.Slot, active, m.Submitted, m.Processed, m.Serial, m.Target, m.Done, m.Collected);
            if (refining == state) return;
            refining = state;
            Emit("npc.914", new
            {
                phase = group.Phase.ToString(), m.Slot, active, m.Submitted, m.Processed, m.Serial, m.Target, m.Done,
                m.Collected, m.Initiative, a.refinementCycles, input = a.lastInput.ToString(), a.experimentalRecipe
            }, target: group.Operator?.Player);
        }

        internal void BeginRoute() => options.Clear();

        internal void Offer(FacilityMap.Passage first, int destination, bool known, int steps, float score, int rank, bool reverse)
        {
            for (int i = 0; i < options.Count; i++)
            {
                var old = options[i];
                if (old.First != first) continue;
                if (old.Rank < rank || old.Rank == rank && old.Score < score)
                    options[i] = (first, destination, known, steps, score, rank, reverse);
                return;
            }
            options.Add((first, destination, known, steps, score, rank, reverse));
        }

        internal void Route(float now, FacilityMap.Area start, FacilityMap.Passage? selected, Intent intent, FacilityZone zone,
            bool needsCheckpoint, bool needsGate, bool wantsGun)
        {
            if (now < nextRoute && origin == start && selected == choice) return;
            origin = start;
            choice = selected;
            nextRoute = now + 2;
            var exits = new object[options.Count];
            for (int i = 0; i < options.Count; i++)
            {
                var e = options[i];
                exits[i] = new
                {
                    via = e.First.To.Index, e.Destination, e.Known, e.Steps, e.Score, e.Rank, e.Reverse,
                    selected = e.First == selected
                };
            }
            Emit("npc.route", new
            {
                from = start.Index, to = selected?.To.Index, intent = intent.ToString(), zone = zone.ToString(),
                needsCheckpoint, needsGate, wantsGun, exits
            }, selected?.Entrance);
        }
    }
}

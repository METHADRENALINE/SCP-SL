using System.Collections.Generic;
using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed class RoomFootpath
{
    private const float Step = .85f;
    private readonly List<Vector3> nodes = new(), path = new();
    private readonly List<int> parents = new();
    private readonly HashSet<Vector3Int> seen = new();
    private readonly SortedSet<(float Score, int Index)> frontier = new();
    private Vector3 origin, goal;
    private float spacing = Step;
    private int cursor, closest;
    private bool partial;
    private float retry, searchStarted;

    internal bool HasPathTo(Vector3 target) => cursor < path.Count && (goal - target).sqrMagnitude <= 2.25f;

    internal void Reset()
    {
        nodes.Clear(); parents.Clear(); seen.Clear(); frontier.Clear(); path.Clear();
        cursor = closest = 0;
        partial = false;
        retry = 0;
    }

    internal bool Next(Vector3 position, Vector3 target, float now, out Vector3 step, out bool searching)
    {
        step = default;
        searching = false;
        if ((goal - target).sqrMagnitude > 2.25f || nodes.Count == 0 ||
            path.Count == 0 && frontier.Count == 0 && now >= retry)
        {
            Reset();
            if (!FacilityMap.Floor(position, out origin, 3.5f)) return false;
            goal = target;
            searchStarted = now;
            spacing = Mathf.Abs(target.y - origin.y) > 1.5f ? .62f : Step;
            Add(origin, -1, 0);
        }
        for (int budget = 0; path.Count == 0 && frontier.Count > 0 && budget < 20; budget++)
        {
            var next = frontier.Min;
            frontier.Remove(next);
            Vector3 floor = nodes[next.Index];
            Vector3 delta = floor - goal;
            float heightTolerance = spacing < Step ? .65f : 1.5f;
            bool arrived = delta.x * delta.x + delta.z * delta.z < 1.8f && Mathf.Abs(delta.y) < heightTolerance;
            if (arrived && !Physics.Linecast(floor + Vector3.up * .85f, new Vector3(goal.x, floor.y + .85f, goal.z), FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore))
            {
                Trace(next.Index, false);
                break;
            }
            if (nodes.Count >= 3200) { frontier.Clear(); break; }
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
            {
                if (x == 0 && z == 0) continue;
                Vector3 offset = new Vector3(x, 0, z) * spacing;
                Vector3 candidate = floor + offset;
                if (!FacilityMap.StandingFloor(candidate, out var to, 4.1f) ||
                    to.y - floor.y > .75f || floor.y - to.y > .75f || seen.Contains(Key(to))) continue;
                if (x != 0 && z != 0 && (!FacilityMap.Floor(floor + offset * .5f, out var mid, 1.55f) ||
                    Mathf.Abs(mid.y - floor.y) > .65f)) continue;
                Vector3 stride = to - floor;
                if (Physics.SphereCast(floor + Vector3.up * .91f, .24f, stride.normalized, out var hit,
                    stride.magnitude, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) &&
                    hit.collider.GetComponentInParent<DoorVariant>() is not BreakableDoor { IsDestroyed: true }) continue;
                Add(to, next.Index, next.Score - Heuristic(floor) + stride.magnitude);
            }
        }
        if (path.Count == 0 && (frontier.Count == 0 || now - searchStarted >= .85f))
        {
            if (closest > 0 && Heuristic(nodes[closest]) + 2.5f < Heuristic(origin))
                Trace(closest, true);
            else if (now - searchStarted >= 3f) frontier.Clear();
        }
        if (path.Count == 0)
        {
            searching = frontier.Count > 0;
            if (!searching && retry == 0) retry = now + 4;
            return false;
        }
        while (cursor < path.Count && Vector2.Distance(new(position.x, position.z), new(path[cursor].x, path[cursor].z)) < spacing * .54f && Mathf.Abs(position.y - .95f - path[cursor].y) < 1f) cursor++;
        if (cursor >= path.Count)
        {
            if (partial) { Reset(); return false; }
            step = target;
            return (target - position).sqrMagnitude < 9f;
        }
        step = path[cursor];
        if ((step - position).sqrMagnitude > 16f) { Reset(); return false; }
        return true;
    }

    private void Trace(int end, bool intermediate)
    {
        for (int i = end; i >= 0; i = parents[i]) path.Add(nodes[i]);
        path.Reverse();
        partial = intermediate;
    }

    private float Heuristic(Vector3 point) => 1.18f * Vector3.Distance(point, goal);
    private Vector3Int Key(Vector3 point) => new(Mathf.RoundToInt((point.x - origin.x) / spacing),
        Mathf.RoundToInt((point.y - origin.y) / .75f), Mathf.RoundToInt((point.z - origin.z) / spacing));

    private void Add(Vector3 point, int parent, float distance)
    {
        if (!seen.Add(Key(point))) return;
        frontier.Add((distance + Heuristic(point), nodes.Count));
        nodes.Add(point);
        parents.Add(parent);
        if (Heuristic(point) < Heuristic(nodes[closest])) closest = nodes.Count - 1;
    }
}

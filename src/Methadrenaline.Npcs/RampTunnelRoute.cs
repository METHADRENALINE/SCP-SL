using UnityEngine;
using PlayerRoles.FirstPersonControl;

namespace Methadrenaline.Npcs;

internal sealed class RampTunnelRoute
{
    private static readonly Vector3[] Nodes =
    {
        new(-6.2f, 0, 0), new(-4.65f, 0, -.75f), new(-3.5f, 0, 0),
        new(4.55f, 2.7f, 0), new(4.55f, 2.7f, -5.55f), new(.45f, 0, -5.55f),
        new(0, 0, -6.5f), new(4.55f, 2.7f, 3f), new(4.55f, 1.5f, 5.55f),
        new(.9f, 0, 5.55f), new(0, 0, 6.5f), new(-.75f, 0, -5.41f),
        new(-2.55f, 0, -5.41f), new(-4.64f, 0, -5.1f),
        new(-4.64f, 0, -4.04f), new(-4.64f, 0, -2.28f)
    };

    private static readonly (int A, int B)[] Links =
    {
        (0, 1), (1, 2), (2, 3), (3, 4), (4, 5), (5, 6), (3, 7), (7, 8), (8, 9),
        (9, 10), (5, 11), (12, 13), (13, 14), (1, 15)
    };

    internal const int LootDoor = 1, Shortcut = 2;
    internal static Vector3 StairFoot => Nodes[5];
    internal static Vector3 StairLanding => Nodes[4];
    internal static Vector3 RampTop => Nodes[3];
    private static readonly int[,,] Next = BuildRoutes();
    private Vector3 plannedTarget;
    private FacilityMap.Passage? exit;
    private int doors, node, end;
    private float closest, progressAt, retryAt, lastUsed;
    private bool handedOff;

    private static int[,,] BuildRoutes()
    {
        int count = Nodes.Length;
        var result = new int[4, count, count];
        var cost = new float[count, count];
        for (int state = 0; state < 4; state++)
        {
            for (int i = 0; i < count; i++)
            for (int j = 0; j < count; j++)
            {
                cost[i, j] = i == j ? 0f : float.PositiveInfinity;
                result[state, i, j] = i == j ? i : -1;
            }
            foreach (var link in Links) Connect(link.A, link.B);
            if ((state & LootDoor) != 0) Connect(11, 12);
            if ((state & Shortcut) != 0) Connect(14, 15);
            for (int k = 0; k < count; k++)
            for (int i = 0; i < count; i++)
            for (int j = 0; j < count; j++)
            {
                float via = cost[i, k] + cost[k, j];
                if (via >= cost[i, j]) continue;
                cost[i, j] = via;
                result[state, i, j] = result[state, i, k];
            }

            void Connect(int a, int b)
            {
                cost[a, b] = cost[b, a] = Vector3.Distance(Nodes[a], Nodes[b]);
                result[state, a, b] = b;
                result[state, b, a] = a;
            }
        }
        return result;
    }

    internal void Reset() { exit = null; lastUsed = float.NegativeInfinity; retryAt = 0; }

    internal bool Step(Transform frame, FacilityMap.Passage? edge, Vector3 position, Vector3 target, int state, float now,
        out Vector3 waypoint, out bool progressed)
    {
        waypoint = default;
        progressed = false;
        if (exit != edge || doors != state || now - lastUsed > 2.5f || (target - plannedTarget).sqrMagnitude > 2.25f)
        {
            plannedTarget = target;
            exit = edge;
            doors = state;
            retryAt = 0;
            node = -1;
            handedOff = false;
        }
        lastUsed = now;
        if (handedOff || now < retryAt) return false;
        Vector3 feet = position - Vector3.up * .95f;
        if (node < 0)
        {
            node = Nearest(frame, feet);
            end = Nearest(frame, target);
            if (node < 0 || end < 0 || Next[state, node, end] < 0) return Retry(now);
            closest = float.PositiveInfinity;
            progressAt = now;
        }
        waypoint = frame.TransformPoint(Nodes[node]);
        float gap = Vector3.Distance(waypoint, feet);
        if (gap < .65f)
        {
            if (node == end)
            {
                handedOff = true;
                return false;
            }
            node = Next[state, node, end];
            waypoint = frame.TransformPoint(Nodes[node]);
            closest = Vector3.Distance(waypoint, feet);
            progressAt = now;
            progressed = true;
        }
        else if (gap < closest - .22f)
        {
            closest = gap;
            progressAt = now;
            progressed = true;
        }
        else if (now - progressAt > 3f) return Retry(now);
        return true;
    }

    private bool Retry(float now)
    {
        node = -1;
        retryAt = now + 2.5f;
        return false;
    }

    private static int Nearest(Transform frame, Vector3 point)
    {
        int best = -1;
        float closest = float.PositiveInfinity;
        Vector3 local = frame.InverseTransformPoint(point);
        for (int i = 0; i < Nodes.Length; i++)
        {
            float gap = (Nodes[i] - local).sqrMagnitude;
            if (gap >= closest || Physics.Linecast(point + Vector3.up, frame.TransformPoint(Nodes[i]) + Vector3.up,
                FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore)) continue;
            best = i;
            closest = gap;
        }
        return best;
    }
}

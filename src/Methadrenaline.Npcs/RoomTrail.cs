using System;
using System.Collections.Generic;

namespace Methadrenaline.Npcs;

internal enum Landmark { Turn, Alcove, Workshop, Shelf, Control }

internal readonly struct TrailPoint(float x, float y, float z, Landmark kind = Landmark.Turn,
    float faceX = 0, float faceZ = 0)
{
    internal readonly float X = x, Y = y, Z = z, FaceX = faceX, FaceZ = faceZ;
    internal readonly Landmark Kind = kind;

    internal float Distance(TrailPoint p)
    {
        float dx = X - p.X, dy = Y - p.Y, dz = Z - p.Z;
        return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}

internal sealed class RoomTrail
{
    internal readonly TrailPoint[] Points;
    internal readonly List<(int To, float Length, bool Jump)>[] Links;

    internal RoomTrail(TrailPoint[] points, int[][] walks, params (int From, int To)[] jumps)
    {
        if (points.Length > TrailPlan.Capacity) throw new ArgumentOutOfRangeException(nameof(points));
        Points = points;
        Links = new List<(int, float, bool)>[points.Length];
        for (int i = 0; i < points.Length; i++) Links[i] = new();
        foreach (var walk in walks)
            for (int i = 1; i < walk.Length; i++)
            {
                Add(walk[i - 1], walk[i], false);
                Add(walk[i], walk[i - 1], false);
            }
        foreach (var jump in jumps) Add(jump.From, jump.To, true);

        void Add(int from, int to, bool jump) =>
            Links[from].Add((to, points[from].Distance(points[to]), jump));
    }
}

internal sealed class TrailPlan
{
    internal const int Capacity = 32;
    private readonly float[] distances = new float[Capacity];
    private readonly int[] previous = new int[Capacity];
    private readonly bool[] jump = new bool[Capacity];
    private readonly int[] path = new int[Capacity];
    private readonly uint[] blocked = new uint[Capacity];
    internal int Count { get; private set; }
    internal int this[int index] => path[Count - index - 1];
    internal bool JumpTo(int index) => jump[this[index]];

    internal void ClearBarriers() => Array.Clear(blocked, 0, blocked.Length);

    internal void AvoidDoor(RoomTrail room, float x, float y, float z, float nx, float nz)
    {
        for (int i = 0; i < room.Points.Length; i++)
        {
            var a = room.Points[i];
            float start = (a.X - x) * nx + (a.Z - z) * nz;
            foreach (var link in room.Links[i])
            {
                var b = room.Points[link.To];
                float end = (b.X - x) * nx + (b.Z - z) * nz;
                if (start * end > 0 || Math.Abs(start - end) < .001f) continue;
                float t = start / (start - end);
                float dx = a.X + (b.X - a.X) * t - x;
                float dz = a.Z + (b.Z - a.Z) * t - z;
                float height = a.Y + (b.Y - a.Y) * t - y;
                if (height >= -.2f && height <= 2.4f && dx * dx + dz * dz < 1.44f)
                    blocked[i] |= 1u << link.To;
            }
        }
    }

    internal void Measure(RoomTrail trail, int start, bool canJump, Random random)
    {
        int size = trail.Points.Length;
        Count = 0;
        for (int i = 0; i < size; i++) distances[i] = float.PositiveInfinity;
        distances[start] = 0;
        previous[start] = -1;
        jump[start] = false;
        uint settled = 0;
        while (true)
        {
            int current = -1;
            float cost = float.PositiveInfinity;
            for (int i = 0; i < size; i++)
                if ((settled & (1u << i)) == 0 && distances[i] < cost)
                    (current, cost) = (i, distances[i]);
            if (current < 0) break;
            settled |= 1u << current;
            foreach (var link in trail.Links[current])
            {
                if (((settled | blocked[current]) & (1u << link.To)) != 0 || link.Jump && !canJump) continue;
                float next = cost + link.Length * (.6f + .8f * (float)random.NextDouble());
                if (next >= distances[link.To]) continue;
                distances[link.To] = next;
                previous[link.To] = current;
                jump[link.To] = link.Jump;
            }
        }
    }

    internal bool To(int end)
    {
        Count = 0;
        if (end < 0 || float.IsPositiveInfinity(distances[end])) return false;
        for (int i = end; i >= 0; i = previous[i]) path[Count++] = i;
        return Count > 1;
    }

    internal static float Interest(float curiosity, float caution, float intelligence, bool need,
        bool familiar, bool crowded, bool full) =>
        Math.Min(.94f, Math.Max(.025f, .08f + .44f * curiosity - .12f * caution +
            (need ? .24f + intelligence * .13f : 0f) + (familiar ? .14f : 0f) -
            (crowded ? .19f : 0f) - (full ? .21f : 0f)));

    internal int Choose(RoomTrail trail, Random random, bool weapon, bool supplies, bool controls,
        float curiosity, uint checkedSpots)
    {
        int selected = -1;
        float total = 0;
        for (int i = 0; i < trail.Points.Length; i++)
        {
            if ((checkedSpots & (1u << i)) != 0 || float.IsPositiveInfinity(distances[i]) || distances[i] == 0) continue;
            float interest = trail.Points[i].Kind switch
            {
                Landmark.Control => controls ? 12f : 0f,
                Landmark.Workshop => weapon ? 3f : .25f + curiosity,
                Landmark.Shelf => supplies ? 2.5f : .35f + curiosity,
                Landmark.Alcove => .45f + curiosity,
                _ => 0f
            };
            if (interest == 0) continue;
            float weight = interest / (1f + distances[i] * (.046f - .032f * curiosity));
            total += weight;
            if (random.NextDouble() * total < weight) selected = i;
        }
        return selected;
    }
}

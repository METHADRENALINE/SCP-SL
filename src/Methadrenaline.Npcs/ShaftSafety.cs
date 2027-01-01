using System;

namespace Methadrenaline.Npcs;

internal static class ShaftSafety
{
    internal static bool AtLanding(float height) => height >= -.85f && height < 3.2f;

    internal static bool Contains(float x, float z, float extent) =>
        Math.Abs(x) < extent && Math.Abs(z) < extent;

    private static bool Crosses(float x, float z, float dx, float dz, float extent)
    {
        if (Math.Abs(x) < extent || x * dx >= 0f) return false;
        float entry = (Math.Sign(x) * extent - x) / dx;
        return entry <= 1f && Math.Abs(z + entry * dz) <= extent;
    }

    internal static bool Clip(float x, float z, float extent, ref float dx, ref float dz)
    {
        if (Contains(x, z, extent))
        {
            if (dz >= 0f) return false;
            dz = 0f;
            return true;
        }
        bool side = Crosses(x, z, dx, dz, extent);
        bool front = Crosses(z, x, dz, dx, extent);
        if (side) dx = 0f;
        if (front) dz = 0f;
        return side || front;
    }

    internal static bool Glance(float curiosity, float roll) => roll < .025f + .27f * curiosity * curiosity;
}

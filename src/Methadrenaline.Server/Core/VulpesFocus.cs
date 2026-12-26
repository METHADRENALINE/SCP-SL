#if SCP_7019
using System;

namespace Methadrenaline.Server.Core;

internal static class VulpesFocus
{
    internal static float Clearance(float x, float y, float z, float dx, float dy, float dz, float halfSegment)
    {
        float horizontal = dx * dx + dz * dz;
        float along = horizontal > .000001f ? Math.Max(0, (x * dx + z * dz) / horizontal) : 0;
        float offset = Math.Max(-halfSegment, Math.Min(halfSegment, dy * along - y));
        y += offset;
        float t = Math.Max(0, x * dx + y * dy + z * dz);
        x -= dx * t;
        y -= dy * t;
        z -= dz * t;
        return (float)Math.Sqrt(x * x + y * y + z * z);
    }
}
#endif

namespace Methadrenaline.Server.Core;

internal static class BullyPush
{
    internal static bool InCabin(float vertical, float impulse, bool inside) =>
        inside && System.Math.Abs(vertical) <= impulse + .01f;

    internal static bool InReach(float separationSquared, float displacementSquared, float radius, float impulse)
    {
        float maxStep = radius + impulse;
        float maxSeparation = radius + maxStep;
        return displacementSquared <= maxStep * maxStep && separationSquared <= maxSeparation * maxSeparation;
    }
}

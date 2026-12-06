namespace Methadrenaline.Server.Core;

internal sealed class HideClimbSync
{
    private float? driftSince;
    private float nextCorrection;

    internal bool ShouldCorrect(float now, float lateralSquared, float height, bool sameWaypoint)
    {
        if (!sameWaypoint || !(lateralSquared <= .49f) || !(System.Math.Abs(height) >= .5f) ||
            float.IsInfinity(height))
        {
            driftSince = null;
            return false;
        }

        driftSince ??= now;
        if (now < driftSince.Value + .35f || now < nextCorrection) return false;
        nextCorrection = now + .9f;
        driftSince = null;
        return true;
    }

    internal void Reset()
    {
        driftSince = null;
        nextCorrection = 0f;
    }
}

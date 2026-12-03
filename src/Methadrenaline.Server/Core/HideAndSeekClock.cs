namespace Methadrenaline.Server.Core;

internal sealed class HideAndSeekClock
{
    internal const int HidingSeconds = 60;
    internal const int HuntSeconds = 420;
    private const int SignalInterval = 30;
    private int nextSignal = SignalInterval;
    internal bool Hunting { get; private set; }
    internal double Deadline { get; private set; }
    internal HideAndSeekClock(double now) => Deadline = now + HidingSeconds;

    internal bool StartHunt(double now)
    {
        if (Hunting || now < Deadline) return false;
        Hunting = true;
        Deadline = now + HuntSeconds;
        return true;
    }

    internal bool SignalDue(double now)
    {
        if (!Hunting || now >= Deadline || now < Deadline - HuntSeconds + nextSignal) return false;
        nextSignal += SignalInterval;
        return true;
    }
}

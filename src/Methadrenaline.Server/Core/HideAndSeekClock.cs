namespace Methadrenaline.Server.Core;

internal sealed class HideAndSeekClock
{
    internal const int HidingSeconds = 60;
    private readonly int huntSeconds;
    private const int SignalInterval = 30;
    private int nextSignal = SignalInterval;
    internal bool Hunting { get; private set; }
    internal double Deadline { get; private set; }
    internal HideAndSeekClock(double now, int huntSeconds)
    {
        this.huntSeconds = huntSeconds;
        Deadline = now + HidingSeconds;
    }

    internal static int HunterCount(int playerCount) => (int)System.Math.Ceiling(playerCount / 5d);

    internal bool StartHunt(double now)
    {
        if (Hunting || now < Deadline) return false;
        Hunting = true;
        Deadline = now + huntSeconds;
        return true;
    }

    internal bool SignalDue(double now)
    {
        if (!Hunting || now >= Deadline || now < Deadline - huntSeconds + nextSignal) return false;
        nextSignal += SignalInterval;
        return true;
    }
}

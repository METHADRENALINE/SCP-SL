using System;
using System.Globalization;

namespace Methadrenaline.Server.Core;

internal static class RoundModifierPolicy
{
    internal const int MinimumPlayers = 7;
    internal const float VoiceRatio = 1.5f;
    internal const float Scale = .4f;
    internal const float Radius = 50f;

    internal static bool Enabled(CommunityRoundMode? mode) =>
        mode is CommunityRoundMode.Plain or CommunityRoundMode.Blackout;

    internal static bool AssignAgent(int players, int roll) => players >= MinimumPlayers && roll < 50;
    internal static bool Infect(int roll) => roll < 30;
}

internal sealed class AgentClock(double now)
{
    private const int Duration = 360;
    private double deadline = now + Duration;
    private int displayed = -1;
    private string label = "";

    internal bool Expired(double at) => at >= deadline;
    internal int Remaining(double at) => (int)Math.Max(0, Math.Min(Duration, Math.Ceiling(deadline - at)));

    internal bool RegisterKill(double at)
    {
        if (Expired(at)) return false;
        deadline = at + Duration;
        return true;
    }

    internal string Hud(double at)
    {
        int seconds = Remaining(at);
        if (displayed == seconds) return label;
        displayed = seconds;
        int green = (int)Math.Round(255d * seconds / Duration);
        return label = string.Format(CultureInfo.InvariantCulture,
            "<align=left><size=25><color=#FF{0:X2}00>{1:00}:{2:00}</color></size></align>", green, seconds / 60, seconds % 60);
    }
}

internal sealed class VirusClock(double onset)
{
    internal const float IncubationSeconds = 120f;
    internal const int Interval = 60;
    internal bool Active { get; private set; }
    private double nextSneeze;

    internal bool Activate(double now)
    {
        if (Active || now < onset) return false;
        Active = true;
        nextSneeze = now + Interval;
        return true;
    }

    internal bool Sneeze(double now)
    {
        if (!Active || now < nextSneeze) return false;
        nextSneeze += (1 + Math.Floor((now - nextSneeze) / Interval)) * Interval;
        return true;
    }
}

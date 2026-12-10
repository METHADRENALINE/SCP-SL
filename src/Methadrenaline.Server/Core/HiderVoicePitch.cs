using System;

namespace Methadrenaline.Server.Core;

internal sealed class HiderVoicePitch(float ratio = HiderVoicePitch.Ratio)
{
    internal const float Ratio = 1.75f;
    private const int DelaySpan = 1440;
    private readonly float[] history = new float[2048];
    private int write;
    private float phase, filtered;

    internal void Reset()
    {
        Array.Clear(history, 0, history.Length);
        write = 0;
        phase = filtered = 0;
    }

    internal void Process(float[] samples, int count)
    {
        for (int i = 0; i < count; i++)
        {
            float input = samples[i];
            if (float.IsNaN(input) || float.IsInfinity(input)) input = 0;
            filtered += .75f * (input - filtered);
            history[write] = filtered;

            // Both taps read faster than the write head. Crossfade as each
            // wraps to the far end of the delay, keeping packet timing intact.
            float other = phase < DelaySpan / 2f ? phase + DelaySpan / 2f : phase - DelaySpan / 2f;
            float blend = 1f - Math.Abs(phase / (DelaySpan / 2f) - 1f);
            blend *= blend * (3f - 2f * blend);
            samples[i] = Read(phase) * blend + Read(other) * (1f - blend);

            write = (write + 1) & (history.Length - 1);
            phase -= ratio - 1f;
            if (phase < 0) phase += DelaySpan;
        }
    }

    private float Read(float delay)
    {
        int whole = (int)delay;
        int tap = (write - whole) & (history.Length - 1);
        float start = history[tap];
        return start + (history[(tap - 1) & (history.Length - 1)] - start) * (delay - whole);
    }
}

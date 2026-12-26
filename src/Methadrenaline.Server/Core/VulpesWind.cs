#if SCP_7019
using System;

namespace Methadrenaline.Server.Core;

internal static class VulpesWind
{
    internal const int Takes = 4;
    internal const int Count = 5 * Takes;
    internal const int Rate = 48000;

    private enum Gust { Pressure, Whip, Double, Reverse, Flutter }

    private struct Band
    {
        private double low, band;

        internal double Filter(double input, double hz, double width)
        {
            double f = hz * (2 * Math.PI / Rate);
            low += f * band;
            band += f * (input - low - width * band);
            return band;
        }
    }

    private static double Pulse(double time, double rise, double decay)
    {
        if (time <= 0 || time >= rise + decay) return 0;
        double x = time < rise ? time / rise : 1 - (time - rise) / decay;
        return x * x * (3 - 2 * x);
    }

    internal static float[] Create(int index)
    {
        var noise = new Random(7019 + index);
        var kind = (Gust)(index / Takes);
        int take = index % Takes;
        double pitch = .79 + .14 * take + noise.NextDouble() * .08;
        double gap = .072 + take * .025;
        var (length, rise, decay, bass, cut, hiss, pulse) = kind switch
        {
            Gust.Pressure => (73, .009, .34, 48, 310, .30, 1.38),
            Gust.Whip => (63, .010 + .005 * take, .22, 67, 1170, 1.02, 1.05),
            Gust.Double => (68, .006, .13, 57, 530, .62, .88),
            Gust.Reverse => (70, .068 + .012 * take, .22, 51, 830, .90, .95),
            _ => (73, .040, .33, 60, 410, .54, .93)
        };
        var samples = new float[480 * (length - take - noise.Next(3))];
        int reflection = Rate * (36 + noise.Next(30)) / 1000;
        Band body = default, rush = default, air = default;
        double phase = 0, peak = 0, n = 0;
        double duration = samples.Length / (double)Rate;
        double color = 1.13 - .085 * take;
        for (int i = 0; i < samples.Length; i++)
        {
            double t = i / (double)Rate;
            double remaining = 1 - i / (samples.Length - 1d);
            double gust = Pulse(t, rise, decay);
            double thump = Pulse(t, .007, .18);
            double sweep = .45 + 1.2 * Pulse(t, rise, .21);
            switch (kind)
            {
                case Gust.Whip:
                    sweep = .32 + 1.48 * Math.Max(0, 1 - t / (.11 + take * .02));
                    break;
                case Gust.Double:
                    gust += .86 * Pulse(t - gap, .032, .19);
                    thump += .72 * Pulse(t - gap, .012, .13);
                    sweep += .85 * Pulse(t - gap, .012, .10);
                    break;
                case Gust.Reverse:
                    thump = Pulse(t - rise + .02, .023, .16);
                    sweep = .21 + 1.65 * Pulse(t, rise, .075);
                    break;
                case Gust.Flutter:
                    double flutter = Math.Sin(t * (140 + 31 * take) / (1 + 2.5 * t));
                    gust *= .8 + .46 * flutter;
                    sweep += .38 * flutter;
                    break;
            }
            double drop = Math.Max(0, 1 - t / (.105 + take * .038));
            phase += (2 * Math.PI / Rate) * pitch * (bass + 104 * drop * drop * drop);
            double impact = pulse * thump * (Math.Sin(phase) + .28 * Math.Sin(phase * 2));
            n += .42 * (noise.NextDouble() * 2 - 1 - n);
            double rumble = body.Filter(n, pitch * (66 + 67 * sweep), 1.1);
            double wind = rush.Filter(n, cut * pitch * sweep, .41 + .13 * take);
            double edge = air.Filter(n, 1050 + 1570 * sweep, 1.15);
            double wake = Pulse(t, .11, duration - .11);
            double echo = i >= reflection ? samples[i - reflection] : 0;
            double sample = Math.Tanh(impact + (gust + .82 * wake) * 8 * rumble +
                color * (gust + .40 * wake) * (2.35 * wind + hiss * edge) + .23 * echo) * Math.Min(1, 12 * remaining);
            peak = Math.Max(peak, Math.Abs(sample));
            samples[i] = (float)sample;
        }
        float gain = (float)(.86 / peak);
        for (int i = 0; i < samples.Length; i++) samples[i] *= gain;
        return samples;
    }
}
#endif

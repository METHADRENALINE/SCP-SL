#if SCP_7019
using Methadrenaline.Server.Core;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class VulpesWindTests
{
    [Fact]
    public void TwentyDistinctBurstsWithCleanEdgesAndHeadroom()
    {
        var clips = Enumerable.Range(0, VulpesWind.Count).Select(VulpesWind.Create).ToArray();
        Assert.Equal(20, clips.Length);
        for (int i = 0; i < clips.Length; i++)
        {
            var samples = clips[i];
            Assert.InRange(samples.Length / (double)VulpesWind.Rate, .58, .73);
            Assert.Equal(0f, samples[0]);
            Assert.Equal(0f, samples[^1]);
            Assert.True(samples.All(float.IsFinite));
            Assert.InRange(samples.Max(Math.Abs), .85f, .87f);
            Assert.InRange(Math.Sqrt(samples.Average(sample => (double)sample * sample)), .24, .36);
            double attack = samples.Take(VulpesWind.Rate / 10).Average(sample => (double)sample * sample);
            double tail = samples.Skip(VulpesWind.Rate * 3 / 10).Average(sample => (double)sample * sample);
            Assert.InRange(tail, .004, .04);
            Assert.True(attack > 5 * tail);
            Assert.DoesNotContain(clips.Take(i), other => samples.SequenceEqual(other));
        }
    }
}
#endif

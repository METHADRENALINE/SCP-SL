using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace Methadrenaline.Server.Core;

internal sealed class FortuneVoiceBank
{
    internal const int SampleRate = 48000;
    internal const int ClipCount = 170;
    private const int FileSignature = 0x31564346;
    private const int MaxClipSamples = SampleRate * 20;
    private const int MaxBankSamples = SampleRate * 600;
    private readonly short[][] clips;

    private FortuneVoiceBank(short[][] clips) => this.clips = clips;

    internal static FortuneVoiceBank Read(Stream source)
    {
        using var gzip = new GZipStream(source, CompressionMode.Decompress, leaveOpen: true);
        using var input = new BinaryReader(gzip);
        if (input.ReadInt32() != FileSignature || input.ReadInt32() != SampleRate || input.ReadInt32() != ClipCount)
            throw new InvalidDataException("Invalid Fortune Coin voice bank header.");

        var clips = new short[ClipCount][];
        int total = 0;
        for (int id = 0; id < clips.Length; id++)
        {
            int count = input.ReadInt32();
            if (count < 1 || count > MaxClipSamples || (total += count) > MaxBankSamples)
                throw new InvalidDataException($"Invalid Fortune Coin voice clip length at {id + 1}.");
            var data = input.ReadBytes(count * sizeof(short));
            if (data.Length != count * sizeof(short)) throw new EndOfStreamException();
            var samples = clips[id] = new short[count];
            Buffer.BlockCopy(data, 0, samples, 0, data.Length);
        }
        if (gzip.ReadByte() != -1) throw new InvalidDataException("Unexpected data after Fortune Coin voice clips.");
        return new FortuneVoiceBank(clips);
    }

    internal float[] Compose(IReadOnlyList<int> parts)
    {
        int length = 0;
        for (int i = 0; i < parts.Count; i++)
            length += clips[parts[i] - 1].Length + Gap(parts[i], i == parts.Count - 1);
        var samples = new float[length];
        int position = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            int id = parts[i];
            foreach (short sample in clips[id - 1]) samples[position++] = sample / 32768f;
            position += Gap(id, i == parts.Count - 1);
        }
        return samples;
    }

    private static int Gap(int id, bool last)
    {
        if (last) return SampleRate * 120 / 1000;
        int milliseconds = id switch
        {
            >= 73 and <= 109 => 32,
            <= 14 or 21 or 23 or 24 or 25 or 26 or 29 or 30 or 31 or 34 or 36 or 42 => 145,
            >= 44 and <= 47 or >= 52 and <= 58 or >= 66 and <= 72 or >= 110 => 145,
            >= 48 and <= 51 => 85,
            _ => 46
        };
        return SampleRate * milliseconds / 1000;
    }
}

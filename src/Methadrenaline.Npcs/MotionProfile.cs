using System;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal enum Gait { Pause, Walk, Run, Strafe, Back, Crouch }

internal sealed class MotionProfile
{
    private static readonly (float[][] Counts, float[][] Turn) Calibration = Load();
    private readonly System.Random random;
    internal readonly float Hearing, Recognition, Trust;
    private Gait gait = Gait.Walk;
    private float resampleAt;
    internal readonly float Boldness, Curiosity, Reaction, AimError, Bias, Intelligence, SelfPreservation;
    internal float Steering { get; private set; }
    internal float Scan { get; private set; }
    internal float TurnSpeed { get; private set; } = 160;

    internal MotionProfile(System.Random random)
    {
        this.random = random;
        Boldness = Range(.22f, .9f);
        Curiosity = Range(.28f, .95f);
        Reaction = Range(.17f, .40f);
        AimError = Range(.55f, 2.8f);
        Bias = random.Next(2) == 0 ? 1f : -1f;
        Intelligence = Range(0, 1);
        SelfPreservation = Range(0, 1);
        Hearing = Range(-1f, 1f);
        Trust = Range(0f, 1f);
        Recognition = .27f + .43f * Intelligence + .11f * Curiosity + Range(0f, .12f);
    }

    internal Gait Sample(float now, bool combat, bool urgent, bool cautious)
    {
        if (now < resampleAt) return gait;
        resampleAt = now + Range(.32f, .65f);
        var row = Calibration.Counts[(int)gait];
        float Weight(Gait candidate) => candidate switch
        {
            Gait.Pause => urgent ? 0f : combat ? .23f : cautious ? .55f : .26f,
            Gait.Run => urgent ? 4.5f : cautious ? .25f : combat ? .65f : 1f + Boldness,
            Gait.Crouch => urgent ? 0 : cautious ? 3f : combat ? 1.15f : .34f,
            Gait.Back => urgent ? 0 : combat ? 1.4f : .25f,
            Gait.Strafe => combat ? 2f : .85f,
            _ => 1.1f
        };
        float total = 0;
        for (int i = 0; i < row.Length; i++) total += row[i] * Weight((Gait)i);
        float choice = Range(0, total);
        for (int i = 0; i < row.Length; i++)
        {
            choice -= row[i] * Weight((Gait)i);
            if (choice >= 0) continue;
            gait = (Gait)i;
            break;
        }
        Steering = gait == Gait.Strafe ? Bias * Range(.14f, combat ? .61f : .34f) : Range(-.11f, .11f);
        Scan = gait == Gait.Back ? Bias * Range(85, 145) : Range(-1, 1) * (cautious ? 34f : 17f);
        float[] turns = Calibration.Turn[(int)gait];
        float middle = random.NextDouble() > .27 ? turns[1] : turns[0];
        TurnSpeed = Mathf.Clamp(Mathf.Lerp(middle, turns[2], Range(.23f, .8f)) + 55f, 75f, 255f);
        return gait;
    }

    internal float Range(float min, float max) => min + (max - min) * (float)random.NextDouble();
    internal void Reset() { gait = Gait.Walk; resampleAt = 0; }

    private static (float[][] Counts, float[][] Turn) Load()
    {
        using var resource = typeof(MotionProfile).Assembly.GetManifestResourceStream("Methadrenaline.Npcs.MotionCalibration.txt")
            ?? throw new InvalidDataException("Movement calibration is missing.");
        using var reader = new StreamReader(resource);
        var rows = new System.Collections.Generic.List<float[]>();
        while (reader.ReadLine() is { } line)
            if (line.Length > 0 && line[0] != '#')
                rows.Add(line.Split(' ').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray());
        if (rows.Count != 12 || rows.Take(6).Any(row => row.Length != 6) ||
            rows.Skip(6).Any(row => row.Length != 3))
            throw new InvalidDataException("Unexpected movement calibration.");
        return (rows.Take(6).ToArray(), rows.Skip(6).ToArray());
    }
}

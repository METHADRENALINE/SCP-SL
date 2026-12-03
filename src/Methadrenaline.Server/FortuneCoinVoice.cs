using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LabApi.Features.Wrappers;
using Methadrenaline.Server.Core;
using UnityEngine;
using Logger = LabApi.Features.Console.Logger;

namespace Methadrenaline.Server;

internal sealed class FortuneCoinVoice : IDisposable
{
    private const int SampleRate = FortuneVoiceBank.SampleRate;
    private const float VoiceGain = 2.8f;
    private readonly string misfortuneClip = "md-coin-misfortune-" + Guid.NewGuid().ToString("N");
    private readonly List<FortuneVoiceBank> banks = new();
    internal IReadOnlyList<FortuneVoiceBank> Banks => banks;
    internal string? MisfortuneClip { get; private set; }

    internal void Enable(Config config)
    {
        try
        {
            if (Path.IsPathRooted(config.FortuneCoinMisfortuneFile) &&
                AudioClipStorage.LoadClip(File.ReadAllBytes(config.FortuneCoinMisfortuneFile), misfortuneClip))
            {
                PrepareMisfortune(AudioClipStorage.AudioClips[misfortuneClip]);
                MisfortuneClip = misfortuneClip;
            }
        }
        catch (Exception error)
        {
            Logger.Warn("[METHADRENALINE] Fortune Coin misfortune audio unavailable: " + error.Message);
        }

        var archives = new[] { config.FortuneCoinVoiceArchive }
            .Concat(config.FortuneCoinVoiceArchives ?? Array.Empty<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.Ordinal);
        foreach (string archive in archives)
        {
            try
            {
                using var stream = File.OpenRead(archive);
                banks.Add(FortuneVoiceBank.Read(stream));
            }
            catch (Exception error)
            {
                Logger.Warn("[METHADRENALINE] Fortune Coin voice unavailable: " + error.Message);
            }
        }
        if (banks.Count != 0)
            Logger.Info($"[METHADRENALINE] Loaded {banks.Count} Fortune Coin voice banks ({FortuneVoiceBank.ClipCount} clips each).");
    }

    internal static float[]? Compose(FortuneVoiceBank? bank, IReadOnlyList<int> parts)
    {
        if (bank == null) return null;
        var samples = bank.Compose(parts);
        Amplify(samples, VoiceGain);
        return samples;
    }

    public void Dispose()
    {
        banks.Clear();
        if (MisfortuneClip != null) AudioClipStorage.DestroyClip(MisfortuneClip);
        MisfortuneClip = null;
    }

    internal sealed class SpeechPlayer(Player source) : IDisposable
    {
        internal const float Warmup = .25f;
        private SpeakerToy? speaker;
        private readonly string name = "md-coin-" + Guid.NewGuid().ToString("N");
        private AudioPlayer? audio;
        private float readyAt;
        private bool ownsClip;

        internal float ReadyIn => UnityEngine.Mathf.Max(0, readyAt - UnityEngine.Time.unscaledTime);

        internal bool Prepare()
        {
            if (audio != null) return true;
            audio = AudioPlayer.Create(name, destroyWhenAllClipsPlayed: false, sendSoundGlobally: false,
                condition: CanHear);
            if (audio == null) return false;
            speaker = SpeakerToy.Create(Vector3.zero, source.ReferenceHub.transform, networkSpawn: false);
            speaker.ControllerId = audio.ControllerID;
            speaker.Volume = 1f;
            speaker.IsSpatial = true;
            speaker.MinDistance = FortuneCoinPolicy.FullVolumeRange;
            speaker.MaxDistance = FortuneCoinPolicy.VoiceRange;
            speaker.Position = Vector3.zero;
            speaker.Base.NetworkPosition = Vector3.zero;
            speaker.Spawn();
            readyAt = Time.unscaledTime + Warmup;
            return true;
        }

        private bool CanHear(ReferenceHub hub)
        {
            if (source.IsDestroyed || hub == null) return false;
            if (hub == source.ReferenceHub) return true;
            return Player.Get(hub) is { IsAlive: true } listener &&
                FortuneCoinPolicy.InEarshot((listener.Position - source.Position).sqrMagnitude);
        }

        internal void PlayCue(string clip) => audio?.AddClip(clip, loop: false);

        internal float Play(float[] samples)
        {
            if (audio == null) return 0;
            Clear();
            AudioClipStorage.AudioClips.Add(name, new AudioClipData(name, SampleRate, 1, samples));
            ownsClip = true;
            audio.AddClip(name, loop: false);
            return (float)samples.Length / SampleRate;
        }

        private void Clear()
        {
            if (audio != null)
                foreach (int clip in System.Linq.Enumerable.ToArray(audio.ClipsById.Keys)) audio.RemoveClipById(clip);
            if (ownsClip) AudioClipStorage.DestroyClip(name);
            ownsClip = false;
        }

        public void Dispose()
        {
            Clear();
            if (speaker is { IsDestroyed: false }) speaker.Destroy();
            speaker = null;
            if (audio == null) return;
            audio.Condition = null;
            audio.Owners.Clear();
            audio.Destroy();
            audio = null;
        }
    }

    internal static void PrepareMisfortune(AudioClipData clip)
    {
        float[] samples = clip.Samples;
        int frames = samples.Length / clip.Channels;
        int cut = Mathf.Min(clip.SampleRate / 4, frames / 2);
        int fade = Mathf.Min(clip.SampleRate / 40, frames - cut);
        Amplify(samples, 6f);
        int end = frames - cut;
        for (int frame = end - fade; frame < end; frame++)
        {
            float gain = (end - 1 - frame) / (float)fade;
            for (int channel = 0; channel < clip.Channels; channel++)
                samples[frame * clip.Channels + channel] *= gain;
        }
        Array.Clear(samples, end * clip.Channels, samples.Length - end * clip.Channels);
    }

    internal static void Amplify(float[] samples, float gain)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            float value = samples[i] * gain;
            float magnitude = Mathf.Abs(value);
            if (magnitude > .75f)
                value = Mathf.Sign(value) * (1f - .0625f / (magnitude - .5f));
            samples[i] = value;
        }
    }
}

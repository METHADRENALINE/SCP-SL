using System;
using System.Collections.Generic;
using System.IO;
using LabApi.Features.Wrappers;
using LabApi.Loader.Features.Paths;
using MEC;
using UnityEngine;
using Logger = LabApi.Features.Console.Logger;

namespace Methadrenaline.Server;

internal sealed class HideAndSeekSignals
{
    internal const float AudibleRadius = 30f;
    private const float FullVolumeRadius = 8f;
    private const float CueGain = 3.2f;
    private readonly string clip = "md-hide-" + Guid.NewGuid().ToString("N");
    private readonly List<(Player Source, AudioPlayer Audio, Speaker Speaker)> playing = new();

    internal void Load()
    {
        if (AudioClipStorage.AudioClips.ContainsKey(clip)) return;
        var relative = Path.Combine("Audio", "hide-and-seek-cue.ogg");
        var path = Path.Combine(PathManager.Plugins.FullName, LabApi.Features.Wrappers.Server.Port.ToString(), relative);
        try
        {
            if (!AudioClipStorage.LoadClip(File.ReadAllBytes(path), clip))
                throw new InvalidDataException("Expected a Vorbis audio clip.");
            float[] samples = AudioClipStorage.AudioClips[clip].Samples;
            FortuneCoinVoice.Amplify(samples, CueGain);
            for (int i = 0; i < samples.Length; i++) samples[i] *= .9f;
        }
        catch (Exception error)
        {
            Logger.Warn("[METHADRENALINE] Hide and Seek cue unavailable: " + error.Message);
        }
    }

    internal bool Play(Player source, Func<Player?, bool> isActiveHunter)
    {
        if (!AudioClipStorage.AudioClips.ContainsKey(clip)) return false;
        var audio = AudioPlayer.Create(clip + "-" + source.NetworkId, destroyWhenAllClipsPlayed: false,
            sendSoundGlobally: false, condition: hub => Player.Get(hub) is { } hunter && isActiveHunter(hunter) &&
                !source.IsDestroyed && source.IsAlive && (hunter.Position - source.Position).sqrMagnitude <= AudibleRadius * AudibleRadius);
        if (audio == null) return false;
        var speaker = audio.AddSpeaker("hider", source.Camera.position, volume: 1f, isSpatial: true, minDistance: FullVolumeRadius, maxDistance: AudibleRadius);
        if (speaker == null) { audio.Destroy(); return false; }
        speaker.Base.NetworkIsStatic = false;
        playing.Add((source, audio, speaker));
        Timing.CallDelayed(BlackoutAudio.SpeakerWarmup, () =>
        {
            if (audio == null) return;
            audio.AddClip(clip, destroyOnEnd: false);
            audio.DestroyWhenAllClipsPlayed = true;
        });
        return true;
    }

    internal void Update()
    {
        for (int i = playing.Count - 1; i >= 0; --i)
        {
            var entry = playing[i];
            if (entry.Audio == null || entry.Source.IsDestroyed || !entry.Source.IsAlive)
            {
                if (entry.Audio != null) entry.Audio.Destroy();
                playing.RemoveAt(i);
                continue;
            }
            entry.Speaker.Position = entry.Source.Camera.position;
            entry.Speaker.Base.NetworkPosition = entry.Speaker.Position;
        }
    }

    internal void Stop()
    {
        foreach (var entry in playing) if (entry.Audio != null) entry.Audio.Destroy();
        playing.Clear();
    }

    internal void Dispose()
    {
        Stop();
        if (AudioClipStorage.AudioClips.ContainsKey(clip)) AudioClipStorage.DestroyClip(clip);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using LabApi.Features.Wrappers;
using LabApi.Loader.Features.Paths;
using MEC;
using Methadrenaline.Server.Core;
using UnityEngine;
using Logger = LabApi.Features.Console.Logger;

namespace Methadrenaline.Server;

internal sealed class RoundModifierAudio
{
    private readonly string intro = "md-o5-" + Guid.NewGuid().ToString("N");
    private readonly string sneeze = "md-sneeze-" + Guid.NewGuid().ToString("N");
    private readonly List<AudioPlayer> playing = new();

    internal void Load()
    {
        Load("agentO5_spawn.ogg", intro);
        Load("shelley_sneeze.ogg", sneeze);
    }

    private static void Load(string file, string key)
    {
        try
        {
            string path = Path.Combine(PathManager.Plugins.FullName, LabApi.Features.Wrappers.Server.Port.ToString(), "Audio", file);
            if (!AudioClipStorage.LoadClip(File.ReadAllBytes(path), key))
                throw new InvalidDataException("Expected a mono Vorbis clip.");
        }
        catch (Exception error)
        {
            Logger.Warn($"[METHADRENALINE] {file} unavailable: {error.Message}");
        }
    }

    internal void Play(Player source, bool personal)
    {
        string key = personal ? intro : sneeze;
        if (!AudioClipStorage.AudioClips.ContainsKey(key)) return;
        var origin = source.Camera.position;
        var life = source.LifeId;
        const float radius = RoundModifierPolicy.Radius;
        var audio = AudioPlayer.Create(key + "-" + source.NetworkId, destroyWhenAllClipsPlayed: false,
            sendSoundGlobally: false, condition: hub => personal
                ? !source.IsDestroyed && hub == source.ReferenceHub && source.IsAlive && source.LifeId == life
                : Player.Get(hub) is { } listener && (listener.Position - origin).sqrMagnitude <= radius * radius);
        if (audio == null) return;
        if (audio.AddSpeaker(key, origin, volume: 1f, isSpatial: !personal, minDistance: 3f, maxDistance: radius) == null)
        {
            audio.Destroy();
            return;
        }
        playing.RemoveAll(a => a == null);
        playing.Add(audio);
        Timing.CallDelayed(BlackoutAudio.SpeakerWarmup, () =>
        {
            if (audio == null) return;
            audio.AddClip(key, destroyOnEnd: false);
            audio.DestroyWhenAllClipsPlayed = true;
        });
    }

    internal void Stop()
    {
        foreach (var player in playing) if (player != null) player.Destroy();
        playing.Clear();
    }

    internal void Unload()
    {
        Stop();
        if (AudioClipStorage.AudioClips.ContainsKey(intro)) AudioClipStorage.DestroyClip(intro);
        if (AudioClipStorage.AudioClips.ContainsKey(sneeze)) AudioClipStorage.DestroyClip(sneeze);
    }
}

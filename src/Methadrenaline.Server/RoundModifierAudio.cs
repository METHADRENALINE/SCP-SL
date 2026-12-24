using System;
using System.IO;
using LabApi.Features.Wrappers;
using LabApi.Loader.Features.Paths;
using Methadrenaline.Server.Core;
using Logger = LabApi.Features.Console.Logger;

namespace Methadrenaline.Server;

internal sealed class RoundModifierAudio
{
    private readonly string intro = "md-o5-" + Guid.NewGuid().ToString("N");
    private readonly string sneeze = "md-sneeze-" + Guid.NewGuid().ToString("N");
    private readonly PlayerAudioCues cues = new();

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

    internal void Play(Player source, bool personal) =>
        cues.Play(source, personal ? intro : sneeze, 3f, RoundModifierPolicy.Radius, personal);

    internal void Stop() => cues.Stop();

    internal void Unload()
    {
        Stop();
        if (AudioClipStorage.AudioClips.ContainsKey(intro)) AudioClipStorage.DestroyClip(intro);
        if (AudioClipStorage.AudioClips.ContainsKey(sneeze)) AudioClipStorage.DestroyClip(sneeze);
    }
}

using System;
using System.IO;
using LabApi.Features.Wrappers;
using LabApi.Loader.Features.Paths;
using Logger = LabApi.Features.Console.Logger;

namespace Methadrenaline.Server;

internal sealed class HideAndSeekSignals
{
    internal const float AudibleRadius = 30f;
    private const float FullVolumeRadius = 8f;
    private const float CueGain = 3.2f;
    private readonly string clip = "md-hide-" + Guid.NewGuid().ToString("N");
    private readonly PlayerAudioCues cues = new();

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

    internal bool Play(Player source) =>
        cues.Play(source, clip, FullVolumeRadius, AudibleRadius);

    internal void Stop() => cues.Stop();

    internal void Dispose()
    {
        Stop();
        if (AudioClipStorage.AudioClips.ContainsKey(clip)) AudioClipStorage.DestroyClip(clip);
    }
}

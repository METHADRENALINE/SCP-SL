using System.Collections.Generic;
using LabApi.Features.Wrappers;
using MEC;
using PlayerRoles;
using PlayerRoles.Spectating;
using UnityEngine;

namespace Methadrenaline.Server;

internal sealed class PlayerAudioCues
{
    private readonly List<AudioPlayer> playing = new();

    internal bool Play(Player source, string clip, float near, float radius, bool personal = false)
    {
        if (source.IsDestroyed || !source.IsAlive || !AudioClipStorage.AudioClips.ContainsKey(clip)) return false;
        int life = source.LifeId;
        var audio = AudioPlayer.Create(clip + "-" + source.NetworkId, destroyWhenAllClipsPlayed: false,
            sendSoundGlobally: false);
        if (audio == null) return false;

        var parent = source.ReferenceHub.transform;
        var offset = personal ? Vector3.zero : parent.InverseTransformPoint(source.Camera.position);
        var speaker = audio.AddSpeaker(clip, offset, volume: 1f, isSpatial: !personal, minDistance: near, maxDistance: radius);
        if (speaker == null)
        {
            audio.Destroy();
            return false;
        }
        var origin = speaker.transform;
        if (!personal) origin.SetParent(parent, false);

        bool Active() => !source.IsDestroyed && source.IsAlive && source.LifeId == life && origin != null;
        float rangeSquared = radius * radius;
        audio.Condition = hub =>
        {
            if (!Active()) return false;
            if (hub == source.ReferenceHub) return true;
            if (personal) return false;
            if (Player.Get(hub) is not { } listener) return false;
            var target = listener.CurrentlySpectating ?? listener;
            if (target.RoleBase is SpectatorRole) return true;
            var position = target.RoleBase is ICameraController camera ? camera.CameraPosition : target.Camera.position;
            return (position - origin.position).sqrMagnitude <= rangeSquared;
        };

        playing.RemoveAll(static player => player == null);
        playing.Add(audio);
        Timing.CallDelayed(BlackoutAudio.SpeakerWarmup, () =>
        {
            if (audio == null) return;
            if (!Active() || audio.Condition == null)
            {
                audio.Destroy();
                return;
            }
            audio.AddClip(clip, destroyOnEnd: false);
            audio.DestroyWhenAllClipsPlayed = true;
        });
        return true;
    }

    internal void Stop()
    {
        foreach (var audio in playing)
        {
            if (audio == null) continue;
            audio.Condition = null;
            audio.Destroy();
        }
        playing.Clear();
    }
}

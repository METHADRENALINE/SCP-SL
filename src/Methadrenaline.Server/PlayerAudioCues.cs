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
        var parent = source.ReferenceHub.transform;
        var offset = personal ? Vector3.zero : parent.InverseTransformPoint(source.Camera.position);
        var audio = Create(source, clip, offset, near, radius, out var emitter, personal);
        if (audio == null || emitter == null) return false;
        if (!personal) emitter.transform.SetParent(parent, false);
        Timing.CallDelayed(BlackoutAudio.SpeakerWarmup, () =>
        {
            if (audio == null) return;
            if (emitter == null || source.IsDestroyed || audio.Condition?.Invoke(source.ReferenceHub) != true)
            {
                audio.Destroy();
                return;
            }
            audio.AddClip(clip, destroyOnEnd: false);
            audio.DestroyWhenAllClipsPlayed = true;
        });
        return true;
    }

    internal AudioPlayer? Create(Player source, string name, Vector3 position, float near, float radius,
        out Speaker? emitter, bool personal = false)
    {
        emitter = null;
        if (source.IsDestroyed || !source.IsAlive) return null;
        int life = source.LifeId;
        var audio = AudioPlayer.Create(name + "-" + source.NetworkId, destroyWhenAllClipsPlayed: false,
            sendSoundGlobally: false);
        if (audio == null) return null;

        emitter = audio.AddSpeaker(name, position, volume: 1f, isSpatial: !personal, minDistance: near, maxDistance: radius);
        if (emitter == null)
        {
            audio.Destroy();
            return null;
        }
        var origin = emitter.transform;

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
        return audio;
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

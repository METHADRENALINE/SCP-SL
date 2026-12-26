using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using Methadrenaline.Server.Core;
using PlayerRoles;
using UnityEngine;
using Logger = LabApi.Features.Console.Logger;

namespace Methadrenaline.Server;

internal enum VulpesThreat { Bullet, Melee, Flash, Blast }

internal sealed partial class Vulpes
{
    private const int WindAttackSamples = VulpesWind.Rate * 120 / 1000;
    private static readonly string[] Clips = new string[VulpesWind.Count];
    private static Vulpes? active;

    private readonly Player player;
    private readonly int life;
    private readonly float oldMaximum;
    private readonly PlayerAudioCues wind = new();
    private AudioPlayer? playback;
    private Speaker? emitter;
    private float speakerReadyAt;
    private float pendingVolume;
    private Vector3 WindPosition => player.Position + Vector3.up * (.45f * player.Scale.y);
    private int lastClip = -1;

    private Vulpes(Player player)
    {
        this.player = player;
        life = player.LifeId;
        oldMaximum = player.MaxHealth;
    }

    internal static void Enable()
    {
        for (int i = 0; i < Clips.Length; i++)
        {
            string key = Clips[i] = "md-vulpes-wind-" + i;
            AudioClipStorage.AudioClips.Add(key, new AudioClipData(key, VulpesWind.Rate, 1, VulpesWind.Create(i)));
        }
        VulpesAttacks.Enable();
#if SCP_7019_AUTO_SPAWN
        VulpesWave.Enable();
#endif
        PlayerRoleManager.OnServerRoleSet += RoleSet;
        PlayerEvents.Joined += VulpesPractice.Joined;
        PlayerEvents.Left += Left;
    }

    internal static bool IsActive(ReferenceHub hub) => active is { } current &&
        ReferenceEquals(current.player.ReferenceHub, hub) && !current.player.IsDestroyed &&
        current.player.LifeId == current.life && current.player.Role == RoleTypeId.NtfCaptain;

    internal static bool HasActive => active is { } current && IsActive(current.player.ReferenceHub);

    internal static void Assign(ReferenceHub hub)
    {
        if (HasActive || Player.Get(hub) is not { IsDestroyed: false, Role: RoleTypeId.NtfCaptain } captain) return;
        Clear();
        var current = active = new Vulpes(captain);
        captain.MaxHealth = 500f;
        captain.Health = 500f;
        if (!captain.IsDummy) RoleHudLocalization.Refresh(hub);
        current.StartWatching();
        current.PrepareWind();
    }

    private void PrepareWind()
    {
        wind.Stop();
        playback = null;
        emitter = null;
        speakerReadyAt = Time.unscaledTime + BlackoutAudio.SpeakerWarmup;
        try
        {
            playback = wind.Create(player, $"md-vulpes-{life}-{Time.frameCount}", WindPosition, 8f, 27f, out emitter);
            if (emitter != null)
            {
                emitter.Base.NetworkIsStatic = false;
                emitter.Base.NetworkMovementSmoothing = 0;
                return;
            }
            Logger.Warn("[METHADRENALINE] No audio controller available for SCP-7019.");
        }
        catch (System.Exception error)
        {
            Logger.Warn("[METHADRENALINE] Wind speaker unavailable: " + error.Message);
        }
        pendingVolume = 0f;
        speakerReadyAt = Time.unscaledTime + .5f;
    }

    internal static void Evade(ReferenceHub hub, Vector3 origin, VulpesThreat threat, float blastRadius = 0f)
    {
        if (active is { } current && IsActive(hub)) current.TryStep(origin, threat, blastRadius);
    }

    private bool TryStep(Vector3 from, VulpesThreat threat, float blastRadius = 0f, Vector3 shotDirection = default)
    {
        if (!HasCounter()) return false;
        rewind?.RestorePosition();
        Vector3 start = player.Position;
        if (!VulpesMovement.TryDodge(player.ReferenceHub, from, threat, blastRadius, shotDirection)) return false;
        float distance = Vector3.Distance(start, player.Position);
        pendingVolume = Mathf.Max(pendingVolume, Mathf.Lerp(.88f, 1f, distance / 4f));
        PlayWind();
        return true;
    }

    private void PlayWind()
    {
        if (Time.unscaledTime < speakerReadyAt) return;
        if (playback == null || emitter == null || emitter.Base == null)
        {
            PrepareWind();
            return;
        }

        emitter.Position = WindPosition;
        emitter.Base.NetworkPosition = emitter.Position;
        AudioClipPlayback? oldest = null;
        foreach (var clip in playback.ClipsById.Values)
        {
            if (clip.ReadPosition == 0)
            {
                pendingVolume = 0f;
                return;
            }
            if (oldest == null || clip.ReadPosition > oldest.ReadPosition) oldest = clip;
        }
        if (oldest != null && playback.ClipsById.Count == 2)
        {
            if (oldest.ReadPosition < WindAttackSamples) return;
            playback.RemoveClipById(oldest.Id);
        }

        foreach (var tail in playback.ClipsById.Values)
        {
            tail.Volume = .27f;
            pendingVolume = Mathf.Min(pendingVolume, .88f);
        }
        int next = Random.Range(0, lastClip < 0 ? Clips.Length : Clips.Length - VulpesWind.Takes);
        if (lastClip >= 0 && next / VulpesWind.Takes >= lastClip / VulpesWind.Takes) next += VulpesWind.Takes;
        lastClip = next;
        playback.AddClip(Clips[next], volume: pendingVolume, destroyOnEnd: false);
        pendingVolume = 0f;
    }

    private static void RoleSet(ReferenceHub hub, RoleTypeId role, RoleChangeReason reason)
    {
        Forget(hub);
        VulpesPractice.RoleChanged(hub);
    }

    internal static void Forget(ReferenceHub hub)
    {
        if (active is { } current && ReferenceEquals(current.player.ReferenceHub, hub)) Clear(false);
    }

    private static void Left(PlayerLeftEventArgs ev)
    {
        if (active?.player == ev.Player) Clear(false);
        VulpesPractice.Left(ev.Player);
    }

    private static void Clear(bool restore = true)
    {
        if (active is not { } current) return;
        active = null;
        current.StopWatching();
        current.wind.Stop();
        var player = current.player;
        if (!restore || player.IsDestroyed || player.LifeId != current.life || player.Role != RoleTypeId.NtfCaptain) return;
        player.MaxHealth = current.oldMaximum;
        player.Health = Mathf.Min(player.Health, current.oldMaximum);
        RoleHudLocalization.Refresh(player.ReferenceHub);
    }

    internal static void Reset()
    {
        Clear();
        VulpesPractice.Stop();
#if SCP_7019_AUTO_SPAWN
        VulpesWave.Reset();
#endif
    }

    internal static void Disable()
    {
        PlayerRoleManager.OnServerRoleSet -= RoleSet;
        PlayerEvents.Joined -= VulpesPractice.Joined;
        PlayerEvents.Left -= Left;
#if SCP_7019_AUTO_SPAWN
        VulpesWave.Disable();
#endif
        VulpesAttacks.Disable();
        Reset();
        foreach (var clip in Clips)
            if (clip != null && AudioClipStorage.AudioClips.ContainsKey(clip)) AudioClipStorage.DestroyClip(clip);
    }
}

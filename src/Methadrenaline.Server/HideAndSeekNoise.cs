using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using NativeThrowable = InventorySystem.Items.ThrowableProjectiles.ThrowableItem;
using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;
using InventorySystem.Items.Pickups;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using PlayerRoles.FirstPersonControl.Thirdperson;
using RueI.API;
using RueI.API.Elements;
using UnityEngine;

namespace Methadrenaline.Server;

internal sealed partial class HideAndSeekRound
{
    private static readonly AccessTools.FieldRef<BasicDoor, AudioSource> DoorSource =
        AccessTools.FieldRefAccess<BasicDoor, AudioSource>("MainSource");
    private bool listening;
    private bool hatDropped;

    private void ListenForNoise(bool enable)
    {
        if (enable == listening) return;
        listening = enable;
        hatDropped = false;
        if (enable)
        {
            AnimatedCharacterModel.OnFootstepPlayed += Step;
            DoorEvents.OnDoorAction += DoorNoise;
            PlayerEvents.Jumped += Jump;
            PlayerEvents.ChangedItem += ChangedItem;
            PlayerEvents.UsedItem += UsedItem;
            PlayerEvents.PickedUpItem += PickedItem;
            PlayerEvents.DroppedItem += Dropped;
            PlayerEvents.Death += DeathNoise;
            PlayerEvents.ThrewProjectile += Threw;
            ServerEvents.ProjectileExploded += Exploded;
        }
        else
        {
            AnimatedCharacterModel.OnFootstepPlayed -= Step;
            DoorEvents.OnDoorAction -= DoorNoise;
            PlayerEvents.Jumped -= Jump;
            PlayerEvents.ChangedItem -= ChangedItem;
            PlayerEvents.UsedItem -= UsedItem;
            PlayerEvents.PickedUpItem -= PickedItem;
            PlayerEvents.DroppedItem -= Dropped;
            PlayerEvents.Death -= DeathNoise;
            PlayerEvents.ThrewProjectile -= Threw;
            ServerEvents.ProjectileExploded -= Exploded;
        }
    }

    private void Step(AnimatedCharacterModel model, float range)
    {
        if (Player.Get(model.OwnerHub) is { } player) Pulse(player, player.Position, range);
    }

    private void DoorNoise(DoorVariant door, DoorAction action, ReferenceHub source)
    {
        if (source == null || Player.Get(source) is not { } player || door is not BasicDoor basic) return;
        if (action is DoorAction.Opened or DoorAction.Closed or DoorAction.AccessDenied)
            Pulse(player, door.transform.position, DoorSource(basic) is { } audio ? audio.maxDistance : 12f);
    }

    private void VoiceNoise(Player player)
    {
        float now = Time.realtimeSinceStartup;
        if (!Hunting || !hiders.TryGetValue(player, out var state) || now < state.NextVoicePulse) return;
        state.NextVoicePulse = now + .4f;
        Pulse(player, player.Camera.position, 20f);
    }

    private void Jump(PlayerJumpedEventArgs ev) => Pulse(ev.Player, ev.Player.Position, 8f);
    private void ChangedItem(PlayerChangedItemEventArgs ev)
    {
        if (ev.NewItem != null) Pulse(ev.Player, ev.Player.Position, 8f);
    }
    private void UsedItem(PlayerUsedItemEventArgs ev) => Pulse(ev.Player, ev.Player.Position, 10f);
    private void PickedItem(PlayerPickedUpItemEventArgs ev) => Pulse(ev.Player, ev.Player.Position, 8f);
    private void Dropped(PlayerDroppedItemEventArgs ev)
    {
        if (ev.Pickup.Serial != hatSerial || !IsHider(ev.Player)) return;
        hatDropped = true;
        Pulse(ev.Player, ev.Player.Position, 8f);
    }
    private void DeathNoise(PlayerDeathEventArgs ev)
    {
        if (ev.OldRole == PlayerRoles.RoleTypeId.ClassD) SendPulse(ev.OldPosition, 15f);
    }
    private void Threw(PlayerThrewProjectileEventArgs ev) => Pulse(ev.Player, ev.Player.Position, 12f);
    private void Exploded(ProjectileExplodedEventArgs ev)
    {
        if (issuedFlashes.Contains(ev.TimedGrenade.Serial)) SendPulse(ev.Position, 45f);
    }

    internal void GrenadeHandling(NativeThrowable item)
    {
        if (Hunting && issuedFlashes.Contains(item.ItemSerial) && Player.Get(item.Owner) is { } player)
            Pulse(player, player.Position, 10f);
    }

    internal void PickupImpact(CollisionDetectionPickup pickup, Collision collision)
    {
        if (!Hunting || collision.contactCount == 0) return;
        if (!issuedFlashes.Contains(pickup.Info.Serial) && !(hatDropped && pickup.Info.Serial == hatSerial)) return;
        float speedSquared = collision.relativeVelocity.sqrMagnitude;
        if (speedSquared >= 8.5f)
            SendPulse(collision.GetContact(0).point, Mathf.Max(4f, pickup.GetRangeOfCollisionVelocity(speedSquared)));
    }

    private void Pulse(Player player, Vector3 position, float range)
    {
        if (Hunting && IsHider(player)) SendPulse(position, range);
    }

    private void SendPulse(Vector3 position, float range)
    {
        if (!Hunting || winner.HasValue || range <= 0) return;
        float now = Time.realtimeSinceStartup;
        foreach (var entry in hunters)
        {
            var hunter = entry.Key;
            if (!IsActiveHunter(hunter)) continue;
            bool npc = RoundParticipants.IsRegistered(hunter);
            float audible = npc ? RoundParticipants.HuntRange(hunter, range) : range;
            if ((hunter.Camera.position - position).sqrMagnitude > audible * audible) continue;
            if (viewers.Contains(hunter)) entry.Value.Echoes.Add(position, now);
            if (npc) RoundParticipants.ReportHuntSound(hunter, position);
        }
    }
}

[HarmonyPatch(typeof(CollisionDetectionPickup), "ProcessCollision")]
internal static class HideAndSeekPickupImpact
{
    private static void Postfix(CollisionDetectionPickup __instance, Collision __0)
        => ServerPlugin.Instance?.HideAndSeek.PickupImpact(__instance, __0);
}

[HarmonyPatch]
internal static class HideAndSeekGrenadeHandling
{
    private static readonly AccessTools.FieldRef<NativeThrowable, System.Diagnostics.Stopwatch> ThrowTimer =
        AccessTools.FieldRefAccess<NativeThrowable, System.Diagnostics.Stopwatch>("ThrowStopwatch");

    private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(NativeThrowable), "ServerProcessInitiation");
        yield return AccessTools.Method(typeof(NativeThrowable), "ServerProcessCancellation");
    }

    private static void Prefix(NativeThrowable __instance, out bool __state)
        => __state = ThrowTimer(__instance).IsRunning;

    private static void Postfix(NativeThrowable __instance, bool __state)
    {
        if (ThrowTimer(__instance).IsRunning != __state)
            ServerPlugin.Instance?.HideAndSeek.GrenadeHandling(__instance);
    }
}

internal sealed class HunterEchoDisplay
{
    private static readonly Tag PulseTag = new("methadrenaline.hide.echoes");
    private const float Lifetime = .72f;
    private const int MaxPulses = 4;
    private readonly List<(Vector3 Position, float Start)> pulses = new(MaxPulses);
    private readonly StringBuilder content = new(960);
    private string? rendered;

    internal void Add(Vector3 position, float now)
    {
        foreach (var pulse in pulses)
            if (now - pulse.Start < .38f && (pulse.Position - position).sqrMagnitude < 2.25f) return;
        if (pulses.Count == MaxPulses) pulses.RemoveAt(0);
        pulses.Add((position, now));
    }

    internal void Draw(Player player, float now)
    {
        while (pulses.Count > 0 && now - pulses[0].Start >= Lifetime) pulses.RemoveAt(0);
        content.Clear();
        var eye = player.Camera;
        var inverseRotation = Quaternion.Inverse(eye.rotation);
        for (int i = pulses.Count - 1; i >= 0; i--)
        {
            var pulse = pulses[i];
            Vector3 offset = inverseRotation * (pulse.Position - eye.position);
            if (!TryProject(offset, out Vector2 position)) continue;
            bool covered = false;
            for (int j = i + 1; j < pulses.Count && !covered; j++)
            {
                Vector3 newer = inverseRotation * (pulses[j].Position - eye.position);
                covered = TryProject(newer, out Vector2 other) && (position - other).sqrMagnitude < 32 * 32;
            }
            if (covered) continue;

            if (content.Length == 0)
                content.Append("<width=32767><margin=0><indent=0><line-indent=0><align=left><line-height=0>")
                    .Append("<font=\"LiberationSans SDF\">");

            float progress = Mathf.Clamp01((now - pulse.Start) / Lifetime);
            float distanceScale = Mathf.Lerp(1.12f, .68f, Mathf.InverseLerp(2f, 35f, offset.magnitude));
            DrawRing(position, progress, distanceScale, 230);
            if (progress >= .17f)
                DrawRing(position, (progress - .17f) / .83f, distanceScale, 105);
        }

        if (content.Length == 0)
        {
            Hide(player);
            return;
        }
        string frame = content.Append("</font></line-height></align></line-indent></indent></margin></width>").ToString();
        if (rendered == frame) return;
        RueDisplay.Get(player).Show(PulseTag, new PositionedHudElement(500, frame));
        rendered = frame;
    }

    private static bool TryProject(Vector3 offset, out Vector2 position)
    {
        position = default;
        if (offset.z <= .08f) return false;
        float x = 420f * offset.x / offset.z;
        float y = 420f * offset.y / offset.z;
        if (Mathf.Abs(x) > 550f || Mathf.Abs(y) > 295f) return false;
        position = new Vector2(600f + x, y);
        return true;
    }

    private void DrawRing(Vector2 position, float progress, float distanceScale, int peakAlpha)
    {
        float fade = 1f - progress;
        int alpha = Mathf.RoundToInt(peakAlpha * fade * fade);
        if (alpha < 6) return;
        float spread = 1f - fade * fade;
        int size = Mathf.RoundToInt(Mathf.Lerp(22f, 63f, spread) * distanceScale);
        content.Append("\n<nobr><pos=").Append(Mathf.RoundToInt(position.x - size * .5f))
            .Append("><voffset=").Append(Mathf.RoundToInt(position.y - size * .35f))
            .Append("><size=").Append(size).Append("><color=#C8E6EF").Append(alpha.ToString("X2"))
            .Append(">\u25CB</color></size></voffset></nobr>");
    }

    internal void Clear(Player player)
    {
        pulses.Clear();
        Hide(player);
    }

    private void Hide(Player player)
    {
        if (rendered != null && !player.IsDestroyed)
        {
            var display = RueDisplay.Get(player);
            display.Remove(PulseTag);
            display.Update();
        }
        rendered = null;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using CustomPlayerEffects;
using Interactables.Interobjects;
using LabApi.Events;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerStatsSystem;
using Respawning.Waves;
using UnityEngine;
using Camera = LabApi.Features.Wrappers.Camera;
using Generator = LabApi.Features.Wrappers.Generator;
using Object = UnityEngine.Object;

namespace Methadrenaline.RoundLog;

internal sealed class GameplayEvents : IDisposable
{
    private static readonly HashSet<string> Excluded = new(StringComparer.Ordinal)
    {
        "ReceivingVoiceMessage", "SendingVoiceMessage", "PreAuthenticating", "PreAuthenticated",
        "Banning", "Banned", "Kicking", "Kicked", "Muting", "Muted", "Unmuting", "Unmuted",
        "ReportingCheater", "ReportedCheater", "ReportingPlayer", "ReportedPlayer",
        "RequestingRaPlayerList", "RequestedRaPlayerList", "RaPlayerListAddingPlayer", "RaPlayerListAddedPlayer",
        "RequestedCustomRaInfo", "RequestingRaPlayersInfo", "RequestedRaPlayersInfo", "RequestingRaPlayerInfo",
        "RequestedRaPlayerInfo", "ChangingBadgeVisibility", "ChangedBadgeVisibility", "ChangingNickname",
        "ChangedNickname", "GroupChanging", "GroupChanged", "BanIssuing", "BanIssued", "BanRevoking",
        "BanRevoked", "BanUpdating", "BanUpdated", "CommandExecuting", "CommandExecuted", "SendingAdminChat",
        "SentAdminChat", "ValidatedVisibility", "StayingInHazard", "RoundEndingConditionsCheck"
    };

    private readonly Recorder recorder;
    private readonly Dictionary<(Player Owner, bool Applied), RadioDrain> drains = new();
    private long nextDrainFlush;
    private readonly List<(EventInfo Event, Delegate Handler)> subscriptions = new();
    private readonly int main = Thread.CurrentThread.ManagedThreadId;
    internal int Count => subscriptions.Count;

    internal GameplayEvents(Recorder recorder)
    {
        this.recorder = recorder;
        Type[] handlers =
        {
            typeof(ObjectiveEvents), typeof(PlayerEvents), typeof(Scp0492Events), typeof(Scp049Events),
            typeof(Scp079Events), typeof(Scp096Events), typeof(Scp106Events), typeof(Scp127Events),
            typeof(Scp173Events), typeof(Scp3114Events), typeof(Scp914Events), typeof(Scp939Events),
            typeof(ScpEvents), typeof(ServerEvents), typeof(WarheadEvents)
        };
        foreach (var group in handlers)
        foreach (var ev in group.GetEvents(BindingFlags.Static | BindingFlags.Public))
        {
            if (Excluded.Contains(ev.Name)) continue;
            string kind = "lab." + group.Name.Substring(0, group.Name.Length - "Events".Length) + "." + ev.Name;
            try
            {
                var signature = ev.EventHandlerType;
                Delegate listener;
                if (signature == typeof(LabEventHandler)) listener = new LabEventHandler(() => recorder.Record(kind));
                else
                {
                    if (!signature.IsGenericType || signature.GetGenericTypeDefinition() != typeof(LabEventHandler<>)) continue;
                    var type = signature.GetGenericArguments()[0];
                    var fields = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                        .Where(p => p.CanRead && !p.IsDefined(typeof(ObsoleteAttribute), false) &&
                            !(ev.Name == "WaveRespawning" && p.Name == "SpawningPlayers") &&
                            p.GetIndexParameters().Length == 0 && !p.PropertyType.IsByRef &&
                            p.PropertyType != typeof(string) && p.PropertyType != typeof(string[])).ToArray();
                    var sink = new Subscription(this, kind, fields);
                    var method = typeof(Subscription).GetMethod(nameof(Subscription.Receive))!.MakeGenericMethod(type);
                    listener = Delegate.CreateDelegate(signature, sink, method);
                }
                ev.AddEventHandler(null, listener);
                subscriptions.Add((ev, listener));
            }
            catch (Exception ex) { recorder.Fault("bind." + kind, ex); }
        }
    }

    public void Dispose()
    {
        foreach (var entry in subscriptions)
        {
            try { entry.Event.RemoveEventHandler(null, entry.Handler); }
            catch (Exception ex) { recorder.Fault("unbind." + entry.Event.Name, ex); }
        }
        subscriptions.Clear();
    }

    private sealed class RadioDrain
    {
        internal int Count, FirstFrame, LastFrame;
        internal long FirstMs, LastMs;
        internal ushort Serial;
        internal float FirstDrain;
        internal double TotalDrain;
        internal List<float>? Ticks;
        internal bool Allowed;
    }

    private void Drain(Player owner, ushort serial, bool applied, float amount, bool allowed)
    {
        var key = (owner, applied);
        if (!drains.TryGetValue(key, out var batch)) drains[key] = batch = new RadioDrain();
        int frame = Time.frameCount;
        long ms = recorder.Milliseconds;
        if (batch.Count > 0 && (batch.Serial != serial || batch.Allowed != allowed ||
            frame != batch.LastFrame + 1)) WriteDrain(owner, applied, batch);
        if (batch.Count == 0)
        {
            batch.FirstMs = ms;
            batch.FirstFrame = frame;
            batch.Serial = serial;
            batch.FirstDrain = amount;
            batch.TotalDrain = 0;
            batch.Ticks = null;
            batch.Allowed = allowed;
        }
        else if (batch.Ticks == null && batch.FirstDrain != amount)
        {
            batch.Ticks = new List<float>(64);
            for (int i = 0; i < batch.Count; i++) batch.Ticks.Add(batch.FirstDrain);
        }
        batch.Ticks?.Add(amount);
        batch.TotalDrain += amount;
        batch.Count++;
        batch.LastMs = ms;
        batch.LastFrame = frame;
    }

    private void WriteDrain(Player owner, bool applied, RadioDrain batch)
    {
        if (batch.Count == 0) return;
        recorder.Record(applied ? "lab.Player.UsedRadio" : "lab.Player.UsingRadio", owner, data: new
        {
            batch.Serial, batch.FirstDrain, batch.TotalDrain, batch.Ticks, batch.Allowed, batch.Count,
            batch.FirstMs, batch.LastMs, batch.FirstFrame, batch.LastFrame
        });
        batch.Count = 0;
    }

    internal void FlushDrains(bool closing = false)
    {
        if (!closing && recorder.Milliseconds < nextDrainFlush) return;
        foreach (var pair in drains) WriteDrain(pair.Key.Owner, pair.Key.Applied, pair.Value);
        if (closing) drains.Clear();
        nextDrainFlush = closing ? 0 : recorder.Milliseconds + 1000;
    }

    private sealed class Subscription(GameplayEvents owner, string kind, PropertyInfo[] fields)
    {
        public void Receive<T>(T ev) where T : EventArgs
        {
            if (Thread.CurrentThread.ManagedThreadId != owner.main)
            {
                owner.recorder.Record(kind);
                return;
            }
            try
            {
                if (ev is PlayerUsingRadioEventArgs before)
                    owner.Drain(before.Player, before.RadioItem.Serial, false, before.Drain, before.IsAllowed);
                else if (ev is PlayerUsedRadioEventArgs after)
                    owner.Drain(after.Player, after.RadioItem.Serial, true, after.Drain, true);
                else owner.Capture(kind, fields, ev);
            }
            catch (Exception ex) { owner.recorder.Fault(kind, ex); }
        }
    }

    private void Capture(string kind, PropertyInfo[] fields, EventArgs ev)
    {
        Player? actor = null, target = null;
        Vector3? point = null;
        Dictionary<string, object>? data = null;
        foreach (var field in fields)
        {
            try
            {
                var value = field.GetValue(ev);
                if (value == null || value is Object obj && !obj) continue;
                if (value is Player player)
                {
                    if (field.Name == "Player") { actor = player; continue; }
                    if (target == null || field.Name is "NewTarget" or "Attacker" or "Target") target = player;
                }
                if (value is Vector3 position && field.Name is "Position" or "OldPosition" or "HitPosition")
                    point = position;
                if (Snapshot(value) is not { } frozen) continue;
                (data ??= new Dictionary<string, object>(fields.Length + 1))[field.Name] = frozen;
            }
            catch (Exception ex) { recorder.Fault(kind + "." + field.Name, ex); }
        }
        try
        {
            if (actor is { IsDestroyed: false, IsHost: false } && actor.RoleBase is IFpcRole fpc && fpc.FpcModule.ModuleReady)
            {
                point ??= actor.Position;
                if (kind is "lab.Player.ShootingWeapon" or "lab.Player.ShotWeapon" or "lab.Player.ThrewProjectile" &&
                    actor.Camera is { } eye && eye)
                {
                    data ??= new Dictionary<string, object>(2);
                    data["Origin"] = Recorder.Vec(eye.position);
                    var direction = eye.forward;
                    data["Forward"] = new[] { direction.x, direction.y, direction.z };
                }
            }
        }
        catch (Exception ex) { recorder.Fault(kind + ".position", ex); }
        recorder.Record(kind, actor, target, point, data);
    }

    private object? Snapshot(object value) => value switch
    {
        bool or byte or short or ushort or int or uint or float or double => value,
        Enum name => name.ToString(),
        Vector3 p => Recorder.Vec(p),
        Quaternion q => new[] { q.x, q.y, q.z, q.w },
        Bounds box => new { center = Recorder.Vec(box.center), size = Recorder.Vec(box.size) },
        Color c => new[] { c.r, c.g, c.b, c.a },
        Player player => recorder.Id(player),
        PlayerRoleBase role => role.RoleTypeId.ToString(),
        Room room => recorder.RoomId(room.Base),
        StatusEffectBase effect => new { type = effect.GetType().Name, effect.Intensity, effect.TimeLeft },
        DamageHandlerBase hit => Damage(hit),
        FirearmItem gun when !gun.IsDestroyed => new
        {
            type = gun.Type.ToString(), gun.Serial, gun.StoredAmmo, gun.ChamberedAmmo, gun.AttachmentsCode
        },
        Item item when !item.IsDestroyed => new { type = item.Type.ToString(), item.Serial },
        Pickup pickup when pickup.Base => new
        {
            pickup.Base.netId, type = pickup.Type.ToString(), pickup.Serial, at = Recorder.Vec(pickup.Position)
        },
        Rigidbody body => new { velocity = Recorder.Vec(body.linearVelocity), spin = Recorder.Vec(body.angularVelocity) },
        InventorySystem.Items.ThrowableProjectiles.ThrowableItem.ProjectileSettings settings => new
        {
            settings.StartVelocity, settings.UpwardsFactor, settings.TriggerTime,
            torque = Recorder.Vec(settings.StartTorque), offset = Recorder.Vec(settings.RelativePosition)
        },
        Ragdoll body when !body.IsDestroyed => new
        {
            body.Base.netId, body.Serial, role = body.Role.ToString(), at = Recorder.Vec(body.Position)
        },
        Door door when !door.IsDestroyed => new
        {
            door.Base.netId, type = door.DoorName.ToString(), door.IsOpened, locked = door.LockReason.ToString()
        },
        BlastDoor blast => blast.netId,
        BreakableWindow window => new { window.netId, window.Health, window.IsBroken },
        Elevator lift when lift.Base => new
        {
            lift.Base.netId, group = lift.Group.ToString(), phase = lift.CurrentSequence.ToString(), lift.CurrentDestinationLevel
        },
        ElevatorPanel panel => new { panel.ColliderId, at = Recorder.Vec(panel.transform.position) },
        Generator generator when generator.Base => new
        {
            generator.Base.netId, generator.IsUnlocked, generator.IsOpen, generator.Activating, generator.Engaged, generator.RemainingTime
        },
        LockerChamber chamber when chamber.Base => new { chamber.Locker.Base.netId, chamber.Id, chamber.IsOpen },
        Structure structure when !structure.IsDestroyed => structure.Base.netId,
        Camera camera when camera.Base => new { camera.Base.SyncId, at = Recorder.Vec(camera.Position) },
        Tesla tesla when tesla.Base => tesla.Base.netId,
        Hazard hazard when !hazard.IsDestroyed => new { type = hazard.GetType().Name, at = Recorder.Vec(hazard.SourcePosition) },
        PocketTeleport teleport when teleport.Base => Recorder.Vec(teleport.Position),
        AdminToy toy when !toy.IsDestroyed => toy.Base.netId,
        AlphaWarheadSyncInfo info => new { info.ScenarioId, type = info.ScenarioType.ToString(), info.InProgress, info.StartTime },
        RespawnWave wave => new { faction = wave.Faction.ToString(), wave.TimeLeft, wave.RespawnTokens },
        SpawnableWaveBase wave => wave.TargetFaction.ToString(),
        IDictionary<Player, RoleTypeId> roles => roles.Take(256).Select(pair =>
            new { actor = recorder.Id(pair.Key), role = pair.Value.ToString() }).ToArray(),
        IEnumerable<Player> players => players.Take(256).Select(recorder.Id).ToArray(),
        IEnumerable<ItemType> items => items.Take(64).Select(type => type.ToString()).ToArray(),
        IDictionary<ItemType, ushort> ammo => ammo.Take(64).ToDictionary(pair => pair.Key.ToString(), pair => pair.Value),
        _ => null
    };

    private static object Damage(DamageHandlerBase handler)
    {
        string type = handler.GetType().Name;
        if (handler is not StandardDamageHandler hit) return new { type };
        object? cause = handler switch
        {
            FirearmDamageHandler shot => new { weapon = shot.WeaponType.ToString(), ammo = shot.AmmoType.ToString() },
            UniversalDamageHandler generic => generic.TranslationId,
            ExplosionDamageHandler blast => blast.ExplosionType.ToString(),
            Scp049DamageHandler plague => plague.DamageSubType.ToString(),
            MicroHidDamageHandler beam => beam.FiringMode.ToString(),
            DisruptorDamageHandler disruptor => disruptor.FiringState.ToString(),
            _ => null
        };
        var attack = handler as AttackerDamageHandler;
        return new
        {
            type, cause, amount = hit.Damage, health = hit.DealtHealthDamage, ahp = hit.AbsorbedAhpDamage,
            hume = hit.AbsorbedHumeDamage, hitbox = hit.Hitbox.ToString(), friendly = attack?.IsFriendlyFire, suicide = attack?.IsSuicide
        };
    }
}

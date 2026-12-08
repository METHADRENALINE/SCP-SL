using System;
using System.Collections.Generic;
using System.Linq;
using CustomPlayerEffects;
using InventorySystem;
using InventorySystem.Items.Pickups;
using InventorySystem.Items.Scp1509;
using InventorySystem.Items.ThrowableProjectiles;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using MEC;
using Methadrenaline.Server.Core;
using Mirror;
using NetworkManagerUtils.Dummies;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.FirstPersonControl.NetworkMessages;
using RueI.API;
using RueI.API.Elements;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Methadrenaline.Server;

internal sealed partial class HideAndSeekRound
{
    private sealed class WallMovement(Player player)
    {
        internal readonly Vector3 Gravity = player.Gravity;
        internal bool Climbing;
        internal float SettleUntil;
        private readonly HideClimbSync sync = new();

        internal void Restore(Player player)
        {
            if (Climbing) player.Gravity = Gravity;
            Climbing = false;
        }

        internal void SyncHeight(Player player, float now, bool onWall)
        {
            if (onWall) SettleUntil = now + 2f;
            if (now >= SettleUntil || player.ReferenceHub.Mode != CentralAuth.ClientInstanceMode.ReadyClient ||
                player.RoleBase is not IFpcRole role || !role.FpcModule.ModuleReady)
            {
                sync.Reset();
                return;
            }

            var module = role.FpcModule;
            var reported = module.Motor.ReceivedPosition;
            Vector3 position = module.Position;
            var offset = reported.Position - position;
            if (!sync.ShouldCorrect(now, offset.x * offset.x + offset.z * offset.z, offset.y,
                    reported.WaypointId == module.RelativePosition.WaypointId))
                return;
            player.ReferenceHub.connectionToClient.Send(new FpcPositionOverrideMessage(position));
        }
    }

    private sealed class Hider(Player player)
    {
        internal readonly int Life = player.LifeId;
        internal readonly Vector3 Scale = player.Scale;
        internal readonly PlayerInfoArea Info = player.InfoArea;
        internal readonly WallMovement Movement = new(player);
        internal NightVision? Vision;
        internal bool Hit;
        internal float NextVoicePulse;
    }
    private sealed class Hunter(Player player)
    {
        internal readonly int Life = player.LifeId;
        internal readonly WallMovement Movement = new(player);
        internal LightSourceToy? Lamp;
        internal readonly HunterEchoDisplay Echoes = new();
    }

    private const float CupScale = .15f;
    private const byte NightVisionIntensity = 100;
    private readonly Dictionary<Player, Hider> hiders = new();
    private readonly HashSet<ushort> issuedFlashes = new();
    private readonly HideAndSeekSignals signals = new();
    private readonly Tag timerTag = new("methadrenaline.hide.timer");
    private readonly HashSet<Player> viewers = new();
    private HideAndSeekArena? planned, arena;
    private HideAndSeekClock? clock;
    private readonly Dictionary<Player, Hunter> hunters = new();
    private Vector3 tower;
    private ushort hatSerial;
    private (Inventory Inventory, ItemType Type)? loadoutGrant;
    private RoundSummary.LeadingTeam? winner;
    private ReferenceHub? soloDummy;
    private Player? soloPlayer;
    private float nextTick;
    internal HideAndSeekRound() => Voice = new VoicePacketProcessor("Hide and Seek", IsHider, () =>
    {
        var dsp = new HiderVoicePitch();
        return (dsp.Process, dsp.Reset);
    }, VoiceNoise);

    internal VoicePacketProcessor Voice { get; }
    internal bool Active => arena != null;
    internal bool SoloActive => soloDummy is not null;
    internal bool Hunting => clock?.Hunting == true;
    internal bool AllowsElevator(Interactables.Interobjects.ElevatorGroup group) => arena?.AllowsElevator(group) == true;
    internal bool IsHunter(Player? player) => player != null && player.Role == RoleTypeId.NtfPrivate &&
        hunters.TryGetValue(player, out var hunter) && player.LifeId == hunter.Life;

    private bool IsHider(Player player) => player.Role == RoleTypeId.ClassD &&
        hiders.TryGetValue(player, out var hider) && hider.Life == player.LifeId;

    internal void Enable()
    {
        ServerEvents.RoundEndingConditionsCheck += CheckEnding;
        ServerEvents.RoundEnding += Ending;
        ServerEvents.WaveRespawning += Respawning;
        PlayerEvents.ChangingRole += ChangingRole;
        PlayerRoleManager.OnServerRoleSet += LeavingRole;
        PlayerEvents.Left += Left;
        PlayerEvents.Cuffing += Cuffing;
        PlayerEvents.InteractingElevator += Elevator;
        PlayerEvents.DroppingItem += Dropping;
        PlayerEvents.PickingUpItem += PickingUp;
        PlayerEvents.PickingUpScp330 += Candy;
        PlayerEvents.Hurting += Hurting;
        PlayerEvents.Hurt += Hurt;
        PlayerEvents.Scp1509Resurrecting += Resurrecting;
        ItemPickupBase.OnPickupAdded += PickupAdded;
    }

    internal bool Plan()
    {
        if (planned != null || Active) return true;
        if (!PlayerRoleLoader.AllRoles.TryGetValue(RoleTypeId.Tutorial, out var template) ||
            template is not IFpcRole { SpawnpointHandler: { } spawn } ||
            !spawn.TryGetSpawnpoint(out tower, out _))
        {
            LabApi.Features.Console.Logger.Warn("[METHADRENALINE] Tutorial tower spawn missing; running Vanilla.");
            return false;
        }
        try { planned = new HideAndSeekArena(); }
        catch (InvalidOperationException error)
        {
            LabApi.Features.Console.Logger.Warn("[METHADRENALINE] " + error.Message + " Running Vanilla.");
            return false;
        }
        return true;
    }

    internal void BeginSolo(Player player, bool asHunter)
    {
        var hub = DummyUtils.SpawnDummy("HideAndSeekTest");
        soloDummy = hub;
        soloPlayer = player;
        hub.authManager.UserId = "ID_Dummy";
        var dummy = Player.Get(hub) ?? throw new InvalidOperationException("Hide and Seek dummy unavailable.");
        Player hunter = asHunter ? player : dummy;
        Player hider = asHunter ? dummy : player;
        if (!Spawn(new[] { hunter, hider }, firstPlayerIsHunter: true) || !IsHunter(hunter) || !IsHider(hider))
            throw new InvalidOperationException("Hide and Seek solo roles could not be assigned.");
    }

    internal bool Spawn(Player[] players, bool firstPlayerIsHunter = false)
    {
        if (Active) return true;
        if (players.Length < 2 || !Plan()) return false;
        arena = planned!;
        planned = null;
        var candidates = (Player[])players.Clone();
        int hunterCount = HideAndSeekClock.HunterCount(candidates.Length);
        for (int i = 0; i < hunterCount; i++)
        {
            int selected = i == 0 && firstPlayerIsHunter ? 0 : Random.Range(i, candidates.Length);
            (candidates[i], candidates[selected]) = (candidates[selected], candidates[i]);
            var player = candidates[i];
            player.SetRole(RoleTypeId.NtfPrivate, RoleChangeReason.RoundStart, RoleSpawnFlags.None);
            hunters.Add(player, new Hunter(player));
            player.Position = tower;
            player.ClearInventory();
            player.CurrentItem = GrantStartingItem(player, ItemType.SCP1509);
        }
        foreach (var player in players)
        {
            if (hunters.ContainsKey(player)) continue;
            player.SetRole(RoleTypeId.ClassD, RoleChangeReason.RoundStart, RoleSpawnFlags.None);
            player.ClearInventory();
            hiders.Add(player, new Hider(player));
            if (GrantStartingItem(player, ItemType.GrenadeFlash) is { } flash)
                issuedFlashes.Add(flash.Serial);
            player.Scale = Vector3.one * CupScale;
            player.InfoArea = (PlayerInfoArea)0;
            player.Position = arena.RandomFloor() + Vector3.up * .25f;
        }
        var round = arena;
        Timing.CallDelayed(0, () => { if (round == arena) Begin(); });
        return true;
    }

    private void Begin()
    {
        if (arena == null || clock != null) return;
        try { PrepareHunt(); }
        catch (Exception error)
        {
            LabApi.Features.Console.Logger.Error("[METHADRENALINE] Hide and Seek setup failed: " + error);
            Finish(RoundSummary.LeadingTeam.Draw);
        }
    }

    private void PrepareHunt()
    {
        arena!.Prepare();
        var hat = Pickup.Create(ItemType.SCP268, arena.RandomFloor() + Vector3.up * .18f);
        hatSerial = (hat ?? throw new InvalidOperationException("SCP-268 pickup unavailable.")).Serial;
        signals.Load();
        ListenForNoise(true);
        clock = new HideAndSeekClock(Time.realtimeSinceStartup, arena.HuntSeconds);
        foreach (var player in hiders.Keys.Concat(hunters.Keys))
        {
            if (player.IsDestroyed || player.IsDummy || player.IsNpc) continue;
            viewers.Add(player);
            RueDisplay.Get(player).Show(timerTag, new DynamicElement(100, () => Timer(player))
                { UpdateInterval = TimeSpan.FromSeconds(.5) });
        }
        StaticUnityMethods.OnFixedUpdate += Tick;
    }

    private string Timer(Player viewer)
    {
        if (clock == null || winner.HasValue || !viewer.IsAlive) return "";
        string template = Hunting ? "Hunt · {0} s"
            : IsHunter(viewer) ? "Wait… · {0} s" : "Hide · {0} s";
        var label = Localizer.Text(viewer.ReferenceHub, template);
        return "<align=left><size=25>" + string.Format(label, Math.Max(0, (int)Math.Ceiling(clock.Deadline - Time.realtimeSinceStartup))) + "</size></align>";
    }

    private void Tick()
    {
        float now = Time.realtimeSinceStartup;
        if (arena == null || clock == null || winner.HasValue) return;
        if (Hunting)
            foreach (var pair in hunters)
                if (pair.Value.Lamp is { IsDestroyed: false } lamp && !pair.Key.IsDestroyed)
                    AimLamp(lamp, pair.Key);
        if (now < nextTick) return;
        nextTick = now + .1f;
        foreach (var player in hunters.Keys.Where(player => !IsActiveHunter(player)).ToArray())
            Forget(player);
        if (hunters.Count == 0)
        { Finish(hiders.Count > 0 ? RoundSummary.LeadingTeam.ChaosInsurgency : RoundSummary.LeadingTeam.Draw); return; }
        if (hiders.Count == 0) { Finish(RoundSummary.LeadingTeam.FacilityForces); return; }
        if (clock.StartHunt(now))
        {
            arena.CutPower();
            foreach (var pair in hiders)
            {
                if (pair.Key.IsDestroyed || !pair.Key.IsAlive ||
                    pair.Key.GetEffect<NightVision>() is not { IsEnabled: false } vision) continue;
                vision.ServerSetState(NightVisionIntensity);
                pair.Value.Vision = vision;
            }
            foreach (var pair in hunters)
            {
                pair.Key.Position = arena.RandomFloor() + Vector3.up;
                pair.Value.Lamp = SpawnLamp(pair.Key);
            }
        }
        if (Hunting && now >= clock.Deadline) { Finish(RoundSummary.LeadingTeam.ChaosInsurgency); return; }
        foreach (var pair in hunters)
        {
            var player = pair.Key;
            if (Hunting)
            {
                if (player.Room?.Zone != arena.Zone && !arena.IsInAllowedElevator(player))
                    player.Position = arena.RandomFloor() + Vector3.up;
                Crawl(player, pair.Value.Movement, now);
                if (viewers.Contains(player)) pair.Value.Echoes.Draw(player, now);
            }
            else
            {
                Vector3 offset = player.Position - tower;
                if (Mathf.Abs(offset.x) > 7f || Mathf.Abs(offset.z) > 7f || offset.y < -1f || offset.y > 4f)
                    player.Position = tower;
            }
        }
        bool call = clock.SignalDue(now);
        foreach (var pair in hiders)
        {
            var player = pair.Key;
            if (player.IsDestroyed || !player.IsAlive || player.LifeId != pair.Value.Life) continue;
            if ((player.Room is not { } room || room.Zone != arena.Zone || room.Name == MapGeneration.RoomName.Pocket) &&
                !arena.IsInAllowedElevator(player))
                player.Position = arena.RandomFloor() + Vector3.up * .25f;
            Crawl(player, pair.Value.Movement, now);
            if (call && signals.Play(player, IsActiveHunter))
                Pulse(player, player.Camera.position, HideAndSeekSignals.AudibleRadius);
        }
        signals.Update();
    }

    private bool IsActiveHunter(Player? player) =>
        player != null && !player.IsDestroyed && player.IsAlive && IsHunter(player);

    private static LightSourceToy SpawnLamp(Player player)
    {
        var lamp = LightSourceToy.Create(Vector3.zero, player.ReferenceHub.transform, networkSpawn: false);
        AimLamp(lamp, player);
        lamp.Base.NetworkPosition = lamp.Transform.localPosition;
        lamp.Base.NetworkRotation = lamp.Transform.localRotation;
        lamp.Base.NetworkScale = lamp.Transform.localScale;
        lamp.Type = LightType.Spot;
        lamp.SpotAngle = 90;
        lamp.InnerSpotAngle = 55;
        lamp.Range = 32;
        lamp.Intensity = 7;
        lamp.ShadowType = LightShadows.None;
        lamp.IsStatic = false;
        lamp.SyncInterval = .05f;
        lamp.MovementSmoothing = 64;
        lamp.Spawn();
        return lamp;
    }

    private static void AimLamp(LightSourceToy lamp, Player player)
    {
        var eye = player.Camera;
        var root = player.ReferenceHub.transform;
        lamp.Transform.localPosition = root.InverseTransformPoint(eye.position + eye.forward * .16f);
        lamp.Transform.localRotation = Quaternion.Inverse(root.rotation) * eye.rotation;
    }

    private static void Crawl(Player player, WallMovement state, float now)
    {
        var eye = player.Camera;
        var forward = Vector3.ProjectOnPlane(eye.forward, Vector3.up).normalized;
        bool onWall = Physics.Raycast(eye.position, forward, out var hit, .5f, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore)
            && Mathf.Abs(hit.normal.y) < .25f;
        if (!onWall)
        {
            state.Restore(player);
            state.SyncHeight(player, now, false);
            return;
        }
        float targetSpeed = Mathf.Abs(eye.forward.y) < .18f ? 0f : Mathf.Sign(eye.forward.y) * 1.3f;
        float acceleration = Mathf.Clamp(Mathf.Round((targetSpeed - player.Velocity.y) * 6), -10, 10);
        var gravity = Vector3.up * acceleration;
        const float lift = .16f;
        if (targetSpeed > 0 && (!state.Climbing || player.Gravity.y <= 0) &&
            player.RoleBase is IFpcRole role && role.FpcModule.IsGrounded &&
            role.FpcModule.CharController is { } capsule)
        {
            float radius = capsule.radius * Mathf.Max(player.Scale.x, player.Scale.z);
            float top = Mathf.Max(0, capsule.height * player.Scale.y / 2 - radius);
            Vector3 upperSphere = capsule.transform.TransformPoint(capsule.center) + Vector3.up * top;
            if (!Physics.SphereCast(upperSphere, radius * .9f, Vector3.up, out _, lift,
                    FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore))
                player.Position += Vector3.up * lift;
        }
        state.Climbing = true;
        if ((player.Gravity - gravity).sqrMagnitude > .01f) player.Gravity = gravity;
        state.SyncHeight(player, now, targetSpeed != 0f);
    }

    private void Finish(RoundSummary.LeadingTeam team)
    {
        winner = team;
        foreach (var pair in hunters) pair.Value.Echoes.Clear(pair.Key);
        if (!Round.IsLocked) Round.End(force: true);
    }

    private void CheckEnding(RoundEndingConditionsCheckEventArgs ev)
    {
        if (Active) ev.CanEnd = winner.HasValue && !Round.IsLocked;
    }
    private void Ending(RoundEndingEventArgs ev)
    {
        if (!Active) return;
        if (winner is { } team) ev.LeadingTeam = team;
        else ev.IsAllowed = false;
    }

    private void Hurting(PlayerHurtingEventArgs ev)
    {
        if (!Active || !ev.IsAllowed) return;
        if (Hunting && !winner.HasValue && Time.realtimeSinceStartup < clock!.Deadline &&
            hiders.TryGetValue(ev.Player, out var hider) && IsHunter(ev.Attacker) && ev.DamageHandler is Scp1509DamageHandler blade)
        {
            blade.Damage = hider.Hit ? ev.Player.Health + ev.Player.ArtificialHealth + 1 : ev.Player.Health / 2;
            return;
        }
        ev.IsAllowed = false;
    }

    private void Hurt(PlayerHurtEventArgs ev)
    {
        if (ev.DamageHandler is Scp1509DamageHandler { DealtHealthDamage: > 0 } &&
            hiders.TryGetValue(ev.Player, out var hider)) hider.Hit = true;
    }

    private void ChangingRole(PlayerChangingRoleEventArgs ev)
    {
        if (Active && ev.ChangeReason is RoleChangeReason.Respawn or RoleChangeReason.RespawnMiniwave
            or RoleChangeReason.LateJoin or RoleChangeReason.Revived or RoleChangeReason.Resurrected)
            ev.IsAllowed = false;
    }
    private void LeavingRole(ReferenceHub hub, RoleTypeId next, RoleChangeReason reason)
    {
        if (Active && Player.Get(hub) is { } player) Forget(player);
    }
    private void Left(PlayerLeftEventArgs ev)
    {
        Forget(ev.Player);
        if (ev.Player != soloPlayer || RoundRestarting.RoundRestart.IsRoundRestarting) return;
        Reset();
        Round.Restart();
    }

    private void Forget(Player player)
    {
        if (hunters.TryGetValue(player, out var hunter))
        {
            hunters.Remove(player);
            hunter.Echoes.Clear(player);
            if (!player.IsDestroyed) hunter.Movement.Restore(player);
            if (hunter.Lamp is { IsDestroyed: false } lamp) lamp.Destroy();
        }
        if (hiders.TryGetValue(player, out var state))
        {
            hiders.Remove(player);
            Voice.Forget(player.NetworkId);
            if (!player.IsDestroyed)
            {
                player.Scale = state.Scale;
                player.InfoArea = state.Info;
                state.Movement.Restore(player);
                if (state.Vision?.Intensity == NightVisionIntensity) state.Vision.ServerDisable();
            }
        }
        if (viewers.Remove(player) && !player.IsDestroyed) RueDisplay.Get(player).Remove(timerTag);
    }
    private void Dropping(PlayerDroppingItemEventArgs ev)
    {
        if (IsHunter(ev.Player) || Active && issuedFlashes.Contains(ev.Item.Serial))
            ev.IsAllowed = false;
    }
    private void Cuffing(PlayerCuffingEventArgs ev) { if (Active) ev.IsAllowed = false; }
    private void Elevator(PlayerInteractingElevatorEventArgs ev)
    {
        if (arena is { } current && !current.AllowsElevator(ev.Elevator.Group)) ev.IsAllowed = false;
    }
    private void Respawning(WaveRespawningEventArgs ev) { if (Active) ev.IsAllowed = false; }
    private void Candy(PlayerPickingUpScp330EventArgs ev) { if (Active) ev.IsAllowed = false; }
    private void PickingUp(PlayerPickingUpItemEventArgs ev)
    {
        if (Active && (!hiders.ContainsKey(ev.Player) || ev.Pickup.Type != ItemType.SCP268 || ev.Pickup.Serial != hatSerial))
            ev.IsAllowed = false;
    }
    private void Resurrecting(PlayerScp1509ResurrectingEventArgs ev) { if (Active) ev.IsAllowed = false; }

    private Item? GrantStartingItem(Player player, ItemType type)
    {
        loadoutGrant = (player.Inventory, type);
        try { return player.AddItem(type); }
        finally { loadoutGrant = null; }
    }

    internal bool AllowsItem(Inventory owner, ItemType type, ushort serial)
    {
        if (!Active) return true;
        if (loadoutGrant is { } grant && owner == grant.Inventory && type == grant.Type) return true;
        return type == ItemType.SCP268 && hatSerial != 0 && serial == hatSerial &&
            Player.Get(owner.gameObject) is { } player && hiders.ContainsKey(player);
    }

    private void PickupAdded(ItemPickupBase native)
    {
        if (arena == null) return;
        var round = arena;
        Timing.CallDelayed(0, () =>
        {
            if (arena != round || !native || native.Info.Serial == hatSerial && native.Info.ItemId == ItemType.SCP268) return;
            if (native is FlashbangGrenade { TargetTime: > 0 } && issuedFlashes.Contains(native.Info.Serial)) return;
            var pickup = Pickup.Get(native);
            if (pickup.IsSpawned && !pickup.IsDestroyed) pickup.Destroy();
        });
    }

    internal void Reset()
    {
        StaticUnityMethods.OnFixedUpdate -= Tick;
        ListenForNoise(false);
        clock = null;
        winner = null;
        foreach (var player in hiders.Keys.ToArray()) Forget(player);
        foreach (var player in hunters.Keys.ToArray()) Forget(player);
        foreach (var player in viewers.ToArray()) Forget(player);
        var dummy = soloDummy;
        soloDummy = null;
        soloPlayer = null;
        if (dummy != null) NetworkServer.Destroy(dummy.gameObject);
        signals.Stop();
        Voice.Reset();
        planned = null;
        var previous = arena;
        arena = null;
        previous?.Restore();
        hatSerial = 0;
        issuedFlashes.Clear();
        nextTick = 0;
    }

    internal void Disable()
    {
        ServerEvents.RoundEndingConditionsCheck -= CheckEnding;
        ServerEvents.RoundEnding -= Ending;
        ServerEvents.WaveRespawning -= Respawning;
        PlayerEvents.ChangingRole -= ChangingRole;
        PlayerRoleManager.OnServerRoleSet -= LeavingRole;
        PlayerEvents.Left -= Left;
        PlayerEvents.Cuffing -= Cuffing;
        PlayerEvents.InteractingElevator -= Elevator;
        PlayerEvents.DroppingItem -= Dropping;
        PlayerEvents.PickingUpItem -= PickingUp;
        PlayerEvents.PickingUpScp330 -= Candy;
        PlayerEvents.Hurting -= Hurting;
        PlayerEvents.Hurt -= Hurt;
        PlayerEvents.Scp1509Resurrecting -= Resurrecting;
        ItemPickupBase.OnPickupAdded -= PickupAdded;
        Reset();
        signals.Dispose();
    }
}

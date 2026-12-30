using System;
using System.Collections.Generic;
using InventorySystem.Items.Firearms.Modules;
using MicroHIDItem = InventorySystem.Items.MicroHID.MicroHIDItem;
using InventorySystem.Items.ToggleableLights;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps.Scp079;
using PlayerRoles.PlayableScps.Scp079.Cameras;
using SwiftArcadeMode.Features;
using SwiftArcadeMode.Features.Humans.Perks;
using SwiftArcadeMode.Features.SCPs.Upgrades;
using UnityEngine;
using static Methadrenaline.RoundLog.Recorder;
using Radio = LabApi.Features.Wrappers.RadioItem;

namespace Methadrenaline.RoundLog;

internal sealed class ActorJournal(Recorder recorder)
{
    private sealed class State
    {
        internal int Tick, Life, Room, Held = -1, Gun, Gear, Effects, Special, Voice, Health, Perks;
        internal RoleTypeId Role;
        internal Vector3 Position;
        internal Vector2 Look;
        internal int Gait;
        internal float Keyframe, Heartbeat, Slow, NextDetail;
        internal bool Active;
    }

    private readonly Dictionary<Player, State> actors = new();
    private int tick;

    internal void Reset() => actors.Clear();

    internal void Tick(float now)
    {
        ++tick;
        foreach (var actor in Player.List)
        {
            if (actor == null || actor.IsDestroyed || actor.IsHost || actor.ReferenceHub.connectionToClient == null ||
                !actor.IsReady && !actor.IsNpc) continue;
            if (!actors.TryGetValue(actor, out var state)) actors[actor] = state = new State();
            state.Tick = tick;
            try { Sample(actor, state, now); }
            catch (Exception ex) { recorder.Fault("actor.sample", ex); }
        }
        foreach (var pair in actors)
        {
            if (pair.Value.Tick == tick || !pair.Value.Active) continue;
            pair.Value.Active = false;
            recorder.Record("actor.absent", pair.Key);
        }
    }

    private void Sample(Player p, State s, float now)
    {
        bool fresh = !s.Active || s.Life != p.LifeId || s.Role != p.Role;
        bool full = fresh || now >= s.Keyframe;
        if (fresh)
        {
            recorder.Record("actor.role", p, data: new { role = p.Role.ToString(), team = p.Team.ToString(), alive = p.IsAlive });
            s.Role = p.Role;
            s.Life = p.LifeId;
            s.Active = true;
            s.Room = 0;
        }
        if (full) s.Keyframe = now + 12f + recorder.Id(p) % 17 * .12f;
        int voice = (p.IsSpeaking ? 1 : 0) | (p.IsUsingRadio ? 2 : 0);
        if (voice != s.Voice || fresh && voice != 0)
        {
            s.Voice = voice;
            recorder.Record("actor.voice", p, data: new { speaking = (voice & 1) != 0, radio = (voice & 2) != 0 });
        }
        if (!p.IsAlive) return;
        if (p.RoleBase is IFpcRole fpc && fpc.FpcModule.ModuleReady)
        {
            var motor = fpc.FpcModule;
            CaptureMove(p, s, now, full, motor.Position, p.LookRotation,
                (int)motor.CurrentMovementState, motor.IsGrounded, 0);
        }
        else if (p.RoleBase is Scp079Role computer && computer.SubroutineModule.TryGetSubroutine<Scp079CurrentCameraSync>(out var sync)
            && sync.TryGetCurrentCamera(out var camera) && camera && camera.CameraAnchor)
        {
            var angles = camera.CameraAnchor.eulerAngles;
            CaptureMove(p, s, now, full, camera.CameraPosition, new Vector2(angles.x, angles.y), -1, false, camera.SyncId);
        }

        var held = p.CurrentItem;
        int serial = held?.Serial ?? 0;
        if (full || serial != s.Held)
        {
            s.Held = serial;
            recorder.Record("actor.hands", p, data: new { serial, item = held?.Type.ToString() ?? "None" });
            s.Gun = -1;
        }
        if (held is FirearmItem gun)
        {
            bool aim = gun.Base.TryGetModule<LinearAdsModule>(out var sights) && sights.AdsTarget;
            bool reload = gun.Base.TryGetModule<IReloaderModule>(out var reloadModule) && reloadModule.IsReloadingOrUnloading;
            int loaded = gun.StoredAmmo, chamber = gun.ChamberedAmmo;
            int code = loaded | chamber << 16 | (aim ? 1 << 27 : 0) | (reload ? 1 << 28 : 0);
            if (full || s.Gun != code)
            {
                recorder.Record("actor.weapon", p, data: new { serial, loaded, chamber, aim, reload });
                s.Gun = code;
            }
        }
        if (now < s.Slow && !full) return;
        s.Slow = now + .19f;
        float hp = Round(p.Health), ahp = Round(p.ArtificialHealth), shield = Round(p.HumeShield);
        int stamina = Mathf.RoundToInt(p.StaminaRemaining * 100f);
        int vitality = (hp, ahp, shield, stamina).GetHashCode();
        if (full || vitality != s.Health)
        {
            recorder.Record("actor.vitals", p, data: new { hp, max = Round(p.MaxHealth), ahp, shield, stamina });
            s.Health = vitality;
        }
        if (!full && now < s.NextDetail) return;
        s.NextDetail = now + .38f;
        try { Inventory(p, s, full); }
        catch (Exception ex) { recorder.Fault("actor.inventory", ex); }
        try { Effects(p, s, full); }
        catch (Exception ex) { recorder.Fault("actor.effects", ex); }
        try { Modifiers(p, s, full); }
        catch (Exception ex) { recorder.Fault("actor.modifiers", ex); }
    }

    private void CaptureMove(Player player, State s, float now, bool full, Vector3 position, Vector2 look,
        int gait, bool grounded, int camera)
    {
        int state = (gait, grounded, camera).GetHashCode();
        if (!full && now < s.Heartbeat && s.Gait == state && (position - s.Position).sqrMagnitude < .0004f &&
            (look - s.Look).sqrMagnitude < .04f) return;
        int room = Room.TryGetRoomAtPosition(position, out var at) ? recorder.RoomId(at.Base) : 0;
        if (room != 0 && s.Room != room)
        {
            recorder.Record("actor.room", player, point: position, data: new { from = s.Room, to = room });
            s.Room = room;
        }
        recorder.Record("actor.move", player, point: position, data: new
        {
            room, pitch = Round(look.x), yaw = Round(look.y), gait, grounded, camera
        });
        s.Gait = state;
        s.Heartbeat = now + 2f;
        s.Position = position;
        s.Look = look;
    }

    private void Inventory(Player p, State s, bool full)
    {
        int signature = 17;
        foreach (var entry in p.Inventory.UserInventory.Items)
        {
            var item = Item.Get(entry.Value);
            if (item == null) continue;
            signature = unchecked(signature * 31 + (entry.Key, item.Type, Detail(item)).GetHashCode());
        }
        foreach (var ammo in p.Ammo) signature = unchecked(signature * 31 + (ammo.Key, ammo.Value).GetHashCode());
        if (!full && s.Gear == signature) return;
        var items = new List<object>(8);
        foreach (var item in p.Items)
        {
            if (item == null) continue;
            object? detail = item switch
            {
                FirearmItem gun => new { loaded = gun.StoredAmmo, chamber = gun.ChamberedAmmo, attachments = gun.AttachmentsCode },
                Radio radio => new { power = radio.IsUsable, charge = radio.BatteryPercent, range = radio.RangeLevel.ToString() },
                KeycardItem card => new { access = card.Permissions.ToString() },
                _ when item.Base is MicroHIDItem micro => new { energy = Round(micro.EnergyManager.Energy),
                    phase = micro.CycleController.Phase.ToString(), broken = micro.BrokenSync.Broken },
                _ when item.Base is ToggleableLightItemBase light => new { lit = light.IsEmittingLight },
                _ => null
            };
            items.Add(new { serial = item.Serial, type = item.Type.ToString(), map = RoundParticipants.IsSiteMap(item.Type, item.Serial), detail });
        }
        var ammoBag = new Dictionary<string, int>();
        foreach (var ammo in p.Ammo) ammoBag[ammo.Key.ToString()] = ammo.Value;
        recorder.Record("actor.inventory", p, data: new { items, ammo = ammoBag });
        s.Gear = signature;
    }

    private static int Detail(Item item) => item switch
    {
        FirearmItem gun => (gun.StoredAmmo, gun.ChamberedAmmo, gun.AttachmentsCode).GetHashCode(),
        Radio radio => (radio.IsUsable, radio.BatteryPercent, radio.RangeLevel).GetHashCode(),
        _ when item.Base is MicroHIDItem micro => (Round(micro.EnergyManager.Energy), micro.CycleController.Phase, micro.BrokenSync.Broken).GetHashCode(),
        _ when item.Base is ToggleableLightItemBase light => light.IsEmittingLight ? 1 : 0,
        _ => 0
    };

    private void Effects(Player p, State s, bool full)
    {
        int code = 17;
        foreach (var effect in p.ReferenceHub.playerEffectsController.AllEffects)
            if (effect.Intensity > 0) code = unchecked(code * 31 + (effect.GetType(), effect.Intensity, effect.Duration).GetHashCode());
        if (!full && code == s.Effects) return;
        var effects = new List<object>();
        foreach (var effect in p.ActiveEffects)
            effects.Add(new { effect = effect.GetType().Name, intensity = effect.Intensity, remaining = Round(effect.TimeLeft) });
        recorder.Record("actor.effects", p, data: effects);
        s.Effects = code;
    }

    private void Modifiers(Player p, State s, bool full)
    {
        bool infected = RoundParticipants.HasShelleyVirus(p), symptoms = RoundParticipants.HasSymptoms(p);
        bool o5 = RoundParticipants.IsCouncilAgent(p), escort = RoundParticipants.IsEscortGuard(p);
        bool hunter = RoundParticipants.IsHunter(p), carrier = RoundParticipants.IsCarrier(p);
        bool detonating = RoundParticipants.BraceletSequenceStarted(p);
        var captor = p.IsDisarmed ? p.DisarmedBy : null;
        int? timer = o5 ? RoundParticipants.CouncilTimeLeft(p) : null;
        int signature = ((infected, symptoms, o5, escort, hunter, carrier), detonating, timer, captor, p.Scale, p.IsDisarmed).GetHashCode();
        if (full || signature != s.Special)
        {
            recorder.Record("actor.modifiers", p, captor, data: new { infected, symptoms, o5, timer, escort, hunter, carrier,
                detained = p.IsDisarmed, detonating, scale = Vec(p.Scale) });
            s.Special = signature;
        }
        int code = 17;
        if (RoundParticipants.HasPerks && PerkManager.Inventories.TryGetValue(p, out var inventory))
        {
            foreach (var perk in inventory.Perks)
                code = unchecked(code * 31 + (perk.GetType(), perk is UpgradePathPerkBase path ? path.Progress : 0).GetHashCode());
            if (full || code != s.Perks)
            {
                var perks = new List<object>();
                foreach (var perk in inventory.Perks)
                    perks.Add(new { perk = perk.GetType().Name, level = perk is UpgradePathPerkBase path ? path.Progress + 1 : 1 });
                recorder.Record("actor.perks", p, data: perks);
            }
        }
        else if (full || code != s.Perks) recorder.Record("actor.perks", p, data: Array.Empty<string>());
        s.Perks = code;
    }
}

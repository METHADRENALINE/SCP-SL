using CustomPlayerEffects;
using HarmonyLib;
using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Jailbird;
using InventorySystem.Items.MicroHID.Modules;
using InventorySystem.Items.Pickups;
using InventorySystem.Items.Scp1509;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.Scp079Events;
using LabApi.Events.Arguments.Scp096Events;
using LabApi.Events.Arguments.Scp173Events;
using LabApi.Events.Arguments.Scp939Events;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps.Scp173;
using PlayerRoles.PlayableScps.Scp3114;
using PlayerRoles.FirstPersonControl.Thirdperson;
using PlayerRoles.PlayableScps.Scp1507;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class NpcService
{
    private static readonly AccessTools.FieldRef<BasicDoor, AudioSource> DoorAudio =
        AccessTools.FieldRefAccess<BasicDoor, AudioSource>("MainSource");

    private static readonly AccessTools.FieldRef<Scp173CharacterModel, AudioSource[]> Scraping =
        AccessTools.FieldRefAccess<Scp173CharacterModel, AudioSource[]>("_footstepSources");

    private void StartHearing()
    {
        Scp1507Model.OnFootstepPlayed += FlamingoHeard;
        CycleController.OnPhaseChanged += MicroHeard;
        PlayerEvents.ProcessedJailbirdMessage += ClubHeard;
        PlayerEvents.ProcessedScp1509Message += BladeHeard;
        PlayerEvents.Jumped += JumpHeard;
        PlayerEvents.ReloadedWeapon += ReloadHeard;
        PlayerEvents.DryFiredWeapon += DryFireHeard;
        PlayerEvents.ThrewProjectile += ThrowHeard;
        PlayerEvents.InteractedLocker += LockerHeard;
        PlayerEvents.InteractedGenerator += GeneratorHeard;
        PlayerEvents.TriggeredTesla += TeslaHeard;
        Scp079Events.UsedTesla += RemoteTeslaHeard;
        Scp096Events.Charged += ChargeHeard;
        Scp173Events.PlayedSound += StatueHeard;
        Scp939Events.Lunged += LungeHeard;
        Scp939Events.Attacked += ClawHeard;
        RoundParticipants.HuntHearingRange += HuntHearing;
        ServerEvents.ElevatorSequenceChanged += LiftHeard;
        ServerEvents.ProjectileExploded += ProjectileHeard;
        ServerEvents.ExplosionSpawned += ExplosionHeard;
    }

    private void StopHearing()
    {
        Scp1507Model.OnFootstepPlayed -= FlamingoHeard;
        CycleController.OnPhaseChanged -= MicroHeard;
        PlayerEvents.ProcessedJailbirdMessage -= ClubHeard;
        PlayerEvents.ProcessedScp1509Message -= BladeHeard;
        PlayerEvents.Jumped -= JumpHeard;
        PlayerEvents.ReloadedWeapon -= ReloadHeard;
        PlayerEvents.DryFiredWeapon -= DryFireHeard;
        PlayerEvents.ThrewProjectile -= ThrowHeard;
        PlayerEvents.InteractedLocker -= LockerHeard;
        PlayerEvents.InteractedGenerator -= GeneratorHeard;
        PlayerEvents.TriggeredTesla -= TeslaHeard;
        Scp079Events.UsedTesla -= RemoteTeslaHeard;
        Scp096Events.Charged -= ChargeHeard;
        Scp173Events.PlayedSound -= StatueHeard;
        Scp939Events.Lunged -= LungeHeard;
        Scp939Events.Attacked -= ClawHeard;
        RoundParticipants.HuntHearingRange -= HuntHearing;
        ServerEvents.ElevatorSequenceChanged -= LiftHeard;
        ServerEvents.ProjectileExploded -= ProjectileHeard;
        ServerEvents.ExplosionSpawned -= ExplosionHeard;
    }

    private float HuntHearing(Player hunter, float radius) =>
        Find(hunter.ReferenceHub)?.AudibleRange(radius) ?? radius;

    private void Hear(Player? source, Vector3 position, float radius, string cue, Footfall sound = Footfall.Unknown)
    {
        if (order.Count == 0 || !Round.IsRoundInProgress || radius <= 0f) return;
        float maximum = HearingRules.Range(radius, 1f);
        float squared = maximum * maximum;
        foreach (var actor in order)
        {
            var listener = actor.Player;
            if (listener == source || !listener.IsAlive) continue;
            if (cue is "claw" or "lunge" && listener.IsHuman && source != null && actor.CanSeeTarget(source))
                actor.WitnessDogAttack();
            if ((listener.Position - position).sqrMagnitude >= squared) continue;
            actor.Hear(source, position, radius, cue, sound);
        }
    }

    private void FootstepHeard(AnimatedCharacterModel model, float range)
    {
        if (order.Count == 0 || Player.Get(model.OwnerHub) is not { RoleBase: IFpcRole role } player) return;
        var movement = role.FpcModule.CurrentMovementState;
        bool quiet = movement is PlayerMovementState.Sneaking or PlayerMovementState.Crouching;
        var identity = role is Scp3114Role { Disguised: true } skeleton ? skeleton.CurIdentity.StolenRole : player.Role;
        if (identity == RoleTypeId.Scp173) return;
        var sound = identity switch
        {
            RoleTypeId.Scp939 => Footfall.Dog,
            RoleTypeId.Scp049 => Footfall.Doctor,
            RoleTypeId.Scp106 => Footfall.OldMan,
            _ when identity.GetTeam() == Team.ChaosInsurgency => Footfall.Chaos,
            _ when identity.IsHuman() => Footfall.Human,
            _ => Footfall.Unknown
        };
        if (sound == Footfall.Dog)
        {
            if (movement != PlayerMovementState.Sprinting || !model.FootstepPlayable) return;
            range = HearingRules.DogRange;
        }
        int silent = player.GetEffect<SilentWalk>() is { IsEnabled: true } effect ? effect.Intensity : 0;
        Hear(player, player.Position, HearingRules.StepRadius(range, quiet, silent), "step", sound);
    }

    private void HearStatue(Player player)
    {
        if (player.RoleBase is not Scp173Role statue || !statue.FpcModule.IsGrounded ||
            statue.FpcModule.CharacterModelInstance is not Scp173CharacterModel model ||
            !statue.SubroutineModule.TryGetSubroutine<Scp173ObserversTracker>(out var observers) || observers.IsObserved)
            return;
        var velocity = statue.FpcModule.Motor.Velocity;
        if (velocity.x * velocity.x + velocity.z * velocity.z < .01f) return;
        float range = Scraping(model) is { Length: > 0 } sources && sources[0] ? sources[0].maxDistance : 16f;
        Hear(player, player.Position, range, "scrape", Footfall.Statue);
    }

    private void FlamingoHeard(Scp1507Model model) =>
        Hear(Player.Get(model.OwnerHub), model.transform.position, 30f, "step");

    private void DoorHeard(DoorVariant door, DoorAction action, ReferenceHub hub)
    {
        if (action is not (DoorAction.Opened or DoorAction.Closed or DoorAction.AccessDenied)) return;
        float range = door is BasicDoor basic && DoorAudio(basic) is { } audio ? audio.maxDistance : 16f;
        Hear(hub == null ? null : Player.Get(hub), door.transform.position + Vector3.up, range, "door");
    }

    private void WeaponHeard(PlayerShotWeaponEventArgs ev)
    {
        float radius = ev.FirearmItem.Base.TryGetModule<AudioModule>(out var module) ? module.FinalGunshotRange : 35f;
        Hear(ev.Player, ev.Player.Position, radius, "gunshot");
    }

    private void MicroHeard(ushort serial, MicroHidPhase phase)
    {
        if (phase is not (MicroHidPhase.WindingUp or MicroHidPhase.Firing or MicroHidPhase.WindingDown)) return;
        foreach (var player in scene)
            if (player.CurrentItem is { Type: ItemType.MicroHID } held && held.Serial == serial)
            {
                Hear(player, player.Position, 24f, "micro");
                return;
            }
    }

    private void ClubHeard(PlayerProcessedJailbirdMessageEventArgs ev)
    {
        if (ev.Message is JailbirdMessageType.AttackTriggered or JailbirdMessageType.ChargeStarted)
            Hear(ev.Player, ev.Player.Position, ev.Message == JailbirdMessageType.ChargeStarted ? 16f : 7f, "swing");
    }

    private void BladeHeard(PlayerProcessedScp1509MessageEventArgs ev)
    {
        if (ev.Message == Scp1509MessageType.AttackTriggered) Hear(ev.Player, ev.Player.Position, 6f, "swing");
    }

    private void JumpHeard(PlayerJumpedEventArgs ev) => Hear(ev.Player, ev.Player.Position, 8f, "jump");
    private void ReloadHeard(PlayerReloadedWeaponEventArgs ev) => Hear(ev.Player, ev.Player.Position, 12f, "reload");
    private void DryFireHeard(PlayerDryFiredWeaponEventArgs ev) => Hear(ev.Player, ev.Player.Position, 5f, "dryfire");
    private void ThrowHeard(PlayerThrewProjectileEventArgs ev) => Hear(ev.Player, ev.Player.Position, 10f, "throw");
    private void ChargeHeard(Scp096ChargedEventArgs ev) => Hear(ev.Player, ev.Player.Position, 22f, "charge");
    private void StatueHeard(Scp173PlayedSoundEventArgs ev) => Hear(ev.Player, ev.Player.Position, 16f, "statue");
    private void ClawHeard(Scp939AttackedEventArgs ev) => Hear(ev.Player, ev.Player.Position, 13f, "claw");
    private void LungeHeard(Scp939LungedEventArgs ev) => Hear(ev.Player, ev.Player.Position, 14f, "lunge");
    private void TeslaHeard(PlayerTriggeredTeslaEventArgs ev) => Hear(null, ev.Tesla.Position, 49f, "tesla");
    private void RemoteTeslaHeard(Scp079UsedTeslaEventArgs ev) => Hear(null, ev.Tesla.Position, 49f, "tesla");
    private void GeneratorHeard(PlayerInteractedGeneratorEventArgs ev) =>
        Hear(ev.Player, ev.Generator.Base.transform.position + Vector3.up, 10f, "generator");

    private void LockerHeard(PlayerInteractedLockerEventArgs ev)
    {
        if (ev.CanOpen) Hear(ev.Player, ev.Locker.Base.transform.position + Vector3.up, 10f, "locker");
    }

    private void LiftHeard(ElevatorSequenceChangedEventArgs ev)
    {
        if (ev.NewSequence is ElevatorChamber.ElevatorSequence.DoorOpening or ElevatorChamber.ElevatorSequence.DoorClosing)
            Hear(null, ev.Elevator.WorldSpaceRelativeBounds.Bounds.center, 18f, "lift");
    }

    private void ProjectileHeard(ProjectileExplodedEventArgs ev)
    {
        if (ev.TimedGrenade.Base is InventorySystem.Items.ThrowableProjectiles.FlashbangGrenade)
            Hear(null, ev.Position, 35f, "explosion");
    }

    private void ExplosionHeard(ExplosionSpawnedEventArgs ev) => Hear(null, ev.Position, 65f, "explosion");

    [HarmonyPatch(typeof(CollisionDetectionPickup), "ProcessCollision")]
    private static class PickupImpact
    {
        private static void Postfix(CollisionDetectionPickup __instance, Collision __0)
        {
            if (NpcPlugin.Instance?.Service is not { } service || service.order.Count == 0 ||
                !Round.IsRoundInProgress || __0.contactCount == 0) return;
            float speed = __0.relativeVelocity.sqrMagnitude;
            if (speed < 8.5f) return;
            float range = Mathf.Max(4f, __instance.Info.WeightKg * .75f);
            service.Hear(null, __0.GetContact(0).point, Mathf.Max(range, __instance.GetRangeOfCollisionVelocity(speed)), "impact");
        }
    }
}

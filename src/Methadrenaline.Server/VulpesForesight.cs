#if SCP_7019
using System.Collections.Generic;
using HarmonyLib;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Jailbird;
using InventorySystem.Items.Scp1509;
using InventorySystem.Items.ThrowableProjectiles;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using MEC;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps.Scp049.Zombies;
using PlayerRoles.PlayableScps.Scp096;
using PlayerRoles.PlayableScps.Scp106;
using PlayerRoles.PlayableScps.Scp3114;
using PlayerRoles.PlayableScps.Scp939;
using UnityEngine;

namespace Methadrenaline.Server;

internal sealed partial class Vulpes
{
    private readonly List<TimeGrenade> grenades = new();
    private CoroutineHandle watch;

    private void StartWatching()
    {
        ThrownProjectile.OnProjectileSpawned += Thrown;
        PlayerEvents.ProcessedJailbirdMessage += Swing;
        PlayerEvents.ProcessedScp1509Message += Swing;
        watch = Timing.RunCoroutine(Watch());
    }

    private void StopWatching()
    {
        Timing.KillCoroutines(watch);
        ThrownProjectile.OnProjectileSpawned -= Thrown;
        PlayerEvents.ProcessedJailbirdMessage -= Swing;
        PlayerEvents.ProcessedScp1509Message -= Swing;
    }

    private void Thrown(ThrownProjectile projectile)
    {
        if (projectile is ExplosionGrenade or FlashbangGrenade) grenades.Add((TimeGrenade)projectile);
    }

    private void Swing(PlayerProcessedJailbirdMessageEventArgs ev)
    {
        if (ev.Message is JailbirdMessageType.AttackTriggered or JailbirdMessageType.ChargeStarted)
            CheckAttacker(ev.Player, true);
    }

    private void Swing(PlayerProcessedScp1509MessageEventArgs ev)
    {
        if (ev.Message == Scp1509MessageType.AttackTriggered)
            CheckAttacker(ev.Player, true);
    }

    private IEnumerator<float> Watch()
    {
        while (true)
        {
            yield return Timing.WaitForSeconds(.06f);
            if (active != this || !IsActive(player.ReferenceHub)) yield break;
            if (!HasCounter())
            {
                pendingVolume = 0f;
                grenades.Clear();
                continue;
            }
            if (pendingVolume > 0f) PlayWind();
            if (CheckGrenades()) continue;
            foreach (var hub in ReferenceHub.AllHubs)
            {
                if (hub == player.ReferenceHub || hub.roleManager.CurrentRole is not IFpcRole ||
                    hub.roleManager.CurrentRole.RoleTypeId == RoleTypeId.Scp173) continue;
                if (Player.Get(hub) is { } attacker && CheckAttacker(attacker)) break;
            }
        }
    }

    private bool CheckAttacker(Player attacker, bool swing = false)
    {
        if (attacker == player || attacker.IsDestroyed || !attacker.IsAlive ||
            !VulpesPractice.IsPracticePair(attacker, player) &&
            !HitboxIdentity.IsEnemy(attacker.ReferenceHub, player.ReferenceHub)) return false;
        var item = attacker.CurrentItem;
        var gun = item as FirearmItem;
        bool ranged = gun != null || item?.Type == ItemType.ParticleDisruptor;
        if (!ranged && !attacker.IsSCP && item?.Type is not (ItemType.Jailbird or ItemType.SCP1509)) return false;

        var camera = attacker.Camera;
        var eye = camera.position;
        var forward = camera.forward;
        var center = player.Position;
        var delta = center - eye;
        float along = Vector3.Dot(delta, forward);
        if (along <= 0f || delta.sqrMagnitude > (ranged ? 10000f : 100f)) return false;

        if (ranged)
        {
            if (gun != null)
            {
                if (gun.StoredAmmo + gun.ChamberedAmmo <= 0) return false;
                foreach (var module in gun.Modules)
                    if (module is IReloaderModule { IsReloadingOrUnloading: true }) return false;
            }
            return AvoidAim(eye, forward);
        }

        var toTarget = center - attacker.Position;
        float distance = toTarget.magnitude;
        if (distance < .01f || Vector3.Dot(forward, toTarget) < .7f * distance || !CanStrike(attacker)) return false;
        float closing = Vector3.Dot(attacker.Velocity, toTarget) / distance;
        bool lunging = attacker.RoleBase is Scp939Role dog &&
            dog.SubroutineModule.TryGetSubroutine<Scp939LungeAbility>(out var leap) &&
            leap.State == Scp939LungeState.Triggered;
        float reach = lunging || swing && item?.Type == ItemType.Jailbird ? 8f : 2.45f;
        return distance <= reach + Mathf.Clamp(closing * .85f, 0f, 5.5f) &&
            !Physics.Linecast(eye, center, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) &&
            TryStep(attacker.Position, VulpesThreat.Melee);
    }

    private bool AvoidAim(Vector3 eye, Vector3 forward)
    {
        var delta = player.Position - eye;
        float along = Vector3.Dot(delta, forward);
        if (along <= 0f || along > 100f) return false;
        float scale = player.Scale.y;
        float half = .72f * scale;
        float margin = .39f * scale + Mathf.Min(.22f, along * .006f);
        if (VulpesMovement.ShotClearance(delta, forward, half) > margin) return false;
        delta.y += Mathf.Clamp(forward.y * along - delta.y, -half, half);
        return !Physics.Linecast(eye, eye + delta, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) &&
            TryStep(eye, VulpesThreat.Bullet, shotDirection: forward);
    }

    private static bool CanStrike(Player attacker) => attacker.RoleBase switch
    {
        Scp096Role shy => shy.StateController.RageState == Scp096RageState.Enraged,
        Scp106Role old => !old.IsStalking && old.Sinkhole.SubmergeProgress == 0f,
        Scp3114Role skeleton => !skeleton.Disguised,
        ZombieRole zombie => !zombie.SubroutineModule.TryGetSubroutine<ZombieConsumeAbility>(out var meal) || !meal.IsInProgress,
        _ => attacker.Role != RoleTypeId.Scp173
    };

    private bool CheckGrenades()
    {
        for (int i = grenades.Count - 1; i >= 0; i--)
        {
            var grenade = grenades[i];
            if (grenade == null || grenade.TargetTime <= NetworkTime.time)
            {
                grenades.RemoveAt(i);
                continue;
            }
            if (grenade.TargetTime - NetworkTime.time > .9) continue;
            var from = grenade.transform.position;
            var target = player.Position;
            var threat = VulpesThreat.Blast;
            int mask = ThrownProjectile.HitBlockerMask;
            float range;
            if (grenade is ExplosionGrenade he) range = he.MaxRadius;
            else
            {
                var flash = (FlashbangGrenade)grenade;
                if (flash.PreviousOwner.Hub == player.ReferenceHub ||
                    !HitboxIdentity.IsDamageable(flash.PreviousOwner.Role, player.Role)) continue;
                target = player.Camera.position;
                threat = VulpesThreat.Flash;
                mask = flash.BlindingMask;
                range = Misc.GetDuration(FlashCurve(flash));
            }
            if ((from - target).sqrMagnitude > range * range ||
                Physics.Linecast(from, target, mask, QueryTriggerInteraction.Ignore) ||
                !TryStep(from, threat, range)) continue;
            grenades.RemoveAt(i);
            return true;
        }
        return false;
    }

    private static readonly AccessTools.FieldRef<FlashbangGrenade, AnimationCurve> FlashCurve =
        AccessTools.FieldRefAccess<FlashbangGrenade, AnimationCurve>("_blindingOverDistance");
}
#endif

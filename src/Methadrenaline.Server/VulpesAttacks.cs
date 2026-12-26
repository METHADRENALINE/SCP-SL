#if SCP_7019
using System;
using HarmonyLib;
using InventorySystem.Items.Scp1509;
using InventorySystem.Items.ThrowableProjectiles;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.Scp049Events;
using LabApi.Events.Arguments.Scp106Events;
using LabApi.Events.Handlers;
using PlayerRoles;
using PlayerRoles.PlayableScps.Scp939;
using PlayerRoles.PlayableScps.Scp1507;
using PlayerRoles.PlayableScps.Scp3114;
using PlayerStatsSystem;
using UnityEngine;

namespace Methadrenaline.Server;

internal static class VulpesAttacks
{
    internal static void Enable()
    {
        PlayerEvents.Hurting += Hurting;
        Scp049Events.Attacking += Touch;
        Scp106Events.TeleportingPlayer += Capture;
    }

    internal static void Disable()
    {
        PlayerEvents.Hurting -= Hurting;
        Scp049Events.Attacking -= Touch;
        Scp106Events.TeleportingPlayer -= Capture;
    }

    private static void Touch(Scp049AttackingEventArgs ev)
    {
        if (!ev.IsAllowed || !Vulpes.CanDodge(ev.Target.ReferenceHub)) return;
        ev.IsAllowed = false;
        Vulpes.Evade(ev.Target.ReferenceHub, ev.Player.Position, VulpesThreat.Melee);
    }

    private static void Capture(Scp106TeleportingPlayerEvent ev)
    {
        if (!ev.IsAllowed || !Vulpes.CanDodge(ev.Target.ReferenceHub)) return;
        ev.IsAllowed = false;
        Vulpes.Evade(ev.Target.ReferenceHub, ev.Player.Position, VulpesThreat.Melee);
    }

    private static void Hurting(PlayerHurtingEventArgs ev)
    {
        if (!ev.IsAllowed || !Vulpes.CanDodge(ev.Player.ReferenceHub)) return;

        VulpesThreat threat;
        switch (ev.DamageHandler)
        {
            case FirearmDamageHandler or DisruptorDamageHandler or Scp018DamageHandler:
                threat = VulpesThreat.Bullet;
                break;
            case ScpDamageHandler scp when scp.Attacker.Role != RoleTypeId.Scp173:
            case Scp939DamageHandler or Scp3114DamageHandler or Scp1507DamageHandler:
            case JailbirdDamageHandler or Scp1509DamageHandler:
                threat = VulpesThreat.Melee;
                break;
            case ExplosionDamageHandler { ExplosionType: ExplosionType.Grenade or ExplosionType.SCP018 or
                ExplosionType.Disruptor or ExplosionType.Jailbird } when !BraceletDeathPresentation.Exploding:
                threat = VulpesThreat.Blast;
                break;
            default:
                return;
        }

        ev.IsAllowed = false;
        var blast = VulpesBlast.Current;
        if (threat == VulpesThreat.Blast && blast.Radius > 0)
            Vulpes.Evade(ev.Player.ReferenceHub, blast.Position, threat, blast.Radius);
        else
            Vulpes.Evade(ev.Player.ReferenceHub, ev.Attacker?.Position ?? ev.Player.Position, threat);
    }
}

[HarmonyPatch(typeof(Scp3114Strangle), "ValidateTarget")]
internal static class VulpesStrangle
{
    private static void Postfix(Scp3114Strangle __instance, ReferenceHub player, ref bool __result)
    {
        if (!__result || !Vulpes.CanDodge(player)) return;
        __result = false;
        Vulpes.Evade(player, __instance.Owner.transform.position, VulpesThreat.Melee);
    }
}

[HarmonyPatch(typeof(ExplosionGrenade), "ExplodeDestructible")]
internal static class VulpesBlast
{
    [ThreadStatic] internal static (Vector3 Position, float Radius) Current;

    private static void Prefix(Vector3 pos, ExplosionGrenade setts, out (Vector3, float) __state)
    {
        __state = Current;
        Current = (pos, setts.MaxRadius);
    }

    private static void Finalizer((Vector3, float) __state) => Current = __state;
}

[HarmonyPatch(typeof(FlashbangGrenade), "ProcessPlayer")]
internal static class VulpesFlashbang
{
    private static bool Prefix(FlashbangGrenade __instance, ReferenceHub hub)
    {
        if (!Vulpes.CanDodge(hub)) return true;
        var origin = __instance.transform.position;
        if (Physics.Linecast(origin, hub.PlayerCameraReference.position, __instance.BlindingMask)) return true;
        Vulpes.Evade(hub, origin, VulpesThreat.Flash);
        return false;
    }
}
#endif

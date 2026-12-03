using System;
using HarmonyLib;
using InventorySystem.Items.ThrowableProjectiles;
using LabApi.Features.Wrappers;
using PlayerStatsSystem;

namespace Methadrenaline.Server;

[HarmonyPatch(typeof(ExplosionGrenade), nameof(ExplosionGrenade.Explode))]
internal static class EscortBraceletDamage
{
    [ThreadStatic] internal static bool Pending;
    [ThreadStatic] internal static bool Active;

    private static void Prefix(out bool __state)
    {
        __state = Active;
        // A regular grenade triggered by the blast gets its own, unmarked scope.
        Active = Pending;
        Pending = false;
    }

    private static void Finalizer(bool __state) => Active = __state;
}

[HarmonyPatch(typeof(AttackerDamageHandler), "ProcessDamage")]
internal static class EscortBraceletDamagePatch
{
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(AttackerDamageHandler __instance, ReferenceHub ply)
    {
        if (__instance is not ExplosionDamageHandler || !BraceletDeathPresentation.IsEscortExplosion(__instance) ||
            Player.Get(ply) is not { IsAlive: true } target || !(target.IsSCP || target.IsHuman)) return;

        if (target.ArtificialHealth > 0) target.ArtificialHealth = 0;
        // The native handler consumes Hume first. Add the entire current shield
        // so the same blast also removes half of the target's maximum health.
        __instance.Damage = target.HumeShield + target.MaxHealth * .5f;
    }
}

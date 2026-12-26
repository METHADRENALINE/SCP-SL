#if SCP_7019
using System.Collections.Generic;
using HarmonyLib;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Firearms.ShotEvents;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace Methadrenaline.Server;

internal sealed partial class Vulpes
{
    private bool handledShot;
    private FpcBacktracker? rewind;

    internal static void Track(ReferenceHub hub, FpcBacktracker tracker)
    {
        if (active is { } current && CanDodge(hub)) current.rewind = tracker;
    }

    internal static void Restored(FpcBacktracker tracker)
    {
        if (active is { } current && current.rewind == tracker) current.rewind = null;
    }

    internal static void BeginShot(HitscanHitregModuleBase gun)
    {
        if (active is not { } current || !CanDodge(current.player.ReferenceHub)) return;
        var owner = gun.Firearm.Owner;
        current.handledShot = false;
        if (owner == null || owner == current.player.ReferenceHub) return;
        current.rewind?.RestorePosition();
        var eye = owner.PlayerCameraReference;
        current.handledShot = current.AvoidAim(eye.position, eye.forward);
    }

    internal static void AvoidShot(Ray ray)
    {
        if (active is not { handledShot: false } current) return;
        current.handledShot = true;
        current.TryStep(ray.origin, VulpesThreat.Bullet, shotDirection: ray.direction);
    }

    internal static bool IsHitbox(Collider collider) => active != null &&
        collider.TryGetComponent<HitboxIdentity>(out var box) && CanDodge(box.TargetHub);
}

[HarmonyPatch(typeof(FpcBacktracker), MethodType.Constructor, typeof(ReferenceHub), typeof(Vector3), typeof(float))]
internal static class VulpesTargetHistory
{
    private static void Postfix(FpcBacktracker __instance, ReferenceHub __0) => Vulpes.Track(__0, __instance);
}

[HarmonyPatch(typeof(FpcBacktracker), nameof(FpcBacktracker.RestorePosition))]
internal static class VulpesRestoreHistory
{
    private static void Postfix(FpcBacktracker __instance) => Vulpes.Restored(__instance);
}

[HarmonyPatch(typeof(HitscanHitregModuleBase), "Fire", typeof(ReferenceHub), typeof(ShotEvent))]
internal static class VulpesShot
{
    private static void Prefix(HitscanHitregModuleBase __instance) => Vulpes.BeginShot(__instance);
}

[HarmonyPatch(typeof(HitscanHitregModuleBase), "ServerAppendPrescan")]
internal static class VulpesBulletPath
{
    private static readonly RaycastHit[] Hits = new RaycastHit[32];

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var original = AccessTools.Method(typeof(Physics), nameof(Physics.Raycast),
            new[] { typeof(Ray), typeof(RaycastHit).MakeByRefType(), typeof(float), typeof(int) });
        return instructions.MethodReplacer(original, AccessTools.Method(typeof(VulpesBulletPath), nameof(Trace)));
    }

    private static bool Trace(Ray ray, out RaycastHit hit, float distance, int mask)
    {
        if (!Physics.Raycast(ray, out hit, distance, mask)) return false;
        if (!Vulpes.IsHitbox(hit.collider)) return true;
        Vulpes.AvoidShot(ray);
        int count = Physics.RaycastNonAlloc(ray, Hits, distance, mask);
        var hits = Hits;
        if (count == Hits.Length)
        {
            hits = Physics.RaycastAll(ray, distance, mask);
            count = hits.Length;
        }
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            if (hits[i].distance >= nearest || Vulpes.IsHitbox(hits[i].collider)) continue;
            hit = hits[i];
            nearest = hit.distance;
        }
        return nearest < float.PositiveInfinity;
    }
}

[HarmonyPatch(typeof(HitscanHitregModuleBase), "ValidateTarget")]
internal static class VulpesPenetratingShot
{
    private static bool Prefix(HitscanHitregModuleBase __instance, IDestructible __0, ref bool __result)
    {
        if (__0 is not HitboxIdentity hit || !Vulpes.CanDodge(hit.TargetHub)) return true;
        __result = false;
        var eye = __instance.Firearm.Owner.PlayerCameraReference;
        Vulpes.AvoidShot(new Ray(eye.position, eye.forward));
        return false;
    }
}
#endif

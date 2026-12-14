using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using CommandSystem;
using HarmonyLib;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using MapGeneration;
using MEC;
using PlayerRoles.FirstPersonControl;
using SwiftArcadeMode.Features;
using SwiftArcadeMode.Features.Humans.Perks;
using SwiftArcadeMode.Features.Scoring;
using SwiftArcadeMode.Utils.Effects;
using UnityEngine;
using ArcadeCore = SwiftArcadeMode.Core;

namespace Methadrenaline.Server;

internal static class ArcadeGate
{
    internal static PerkRoundController? Controller => ServerPlugin.Instance?.PerkRounds;
    internal static bool Allowed => Controller == null || Controller.Active || Controller.Cleaning;
}

[HarmonyPatch(typeof(ServerEvents), nameof(ServerEvents.OnRoundStarted))]
internal static class ChoosePerkRoundPatch
{
    [HarmonyPriority(Priority.First)]
    private static void Prefix() => ArcadeGate.Controller?.BeginRound();
    private static void Postfix() => ArcadeGate.Controller?.Announce();
}

[HarmonyPatch]
internal static class ResetPerkRoundPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(ServerEvents), nameof(ServerEvents.OnWaitingForPlayers));
        yield return AccessTools.Method(typeof(ServerEvents), nameof(ServerEvents.OnRoundRestarted));
    }
    [HarmonyPriority(Priority.First)]
    private static void Prefix() => ArcadeGate.Controller?.Reset();
}

[HarmonyPatch(typeof(ServerEvents), nameof(ServerEvents.OnRoundEnded))]
internal static class EndPerkRoundPatch
{
    private static void Postfix() => ArcadeGate.Controller?.Suspend();
}

[HarmonyPatch]
internal static class BlockArcadeCommandsPatch
{
    private static IEnumerable<MethodBase> TargetMethods() => typeof(ArcadeCore).Assembly.GetTypes().Where(t => !t.IsAbstract && typeof(ICommand).IsAssignableFrom(t)).Select(t => AccessTools.Method(t, "Execute")).Where(m => m != null).Distinct();
    private static bool Prefix(ref bool __result, ref string response)
    {
        if (ArcadeGate.Allowed) return true;
        response = PerkRoundController.DisabledMessage;
        __result = false;
        return false;
    }
}

[HarmonyPatch]
internal static class BlockArcadePerkGrantsPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(PerkInventory), nameof(PerkInventory.AddPerk));
        foreach (var method in typeof(PerkManager).GetMethods().Where(m => m.Name == nameof(PerkManager.GivePerk))) yield return method;
    }
    private static bool Prefix(ref bool __result)
    {
        if (ArcadeGate.Allowed) return true;
        __result = false;
        return false;
    }
}

[HarmonyPatch]
internal static class BlockArcadeEntryPointsPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(ArcadeCore), nameof(ArcadeCore.FixedUpdate));
        yield return AccessTools.Method(typeof(PerkSpawner), nameof(PerkSpawner.SpawnPerk));
        yield return AccessTools.Method(typeof(CustomEffectManager), nameof(CustomEffectManager.AddCustomEffect));
        yield return AccessTools.Method(typeof(ScoringManager), nameof(ScoringManager.AddScore));
    }
    private static bool Prefix() => ArcadeGate.Allowed;
}

[HarmonyPatch(typeof(PerkSpawnRulesBasic), nameof(PerkSpawnRulesBasic.SpawnPerks))]
internal static class PerkRoomSpawnPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var position = AccessTools.PropertyGetter(typeof(Room), nameof(Room.Position));
        var up = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.up));
        return new CodeMatcher(instructions)
            .MatchStartForward(new CodeMatch(i => i.Calls(position)), new CodeMatch(i => i.Calls(up)),
                new CodeMatch(OpCodes.Ldc_R4, 2f), new CodeMatch(OpCodes.Call, AccessTools.Method(typeof(Vector3), "op_Multiply", new[] { typeof(Vector3), typeof(float) })),
                new CodeMatch(OpCodes.Call, AccessTools.Method(typeof(Vector3), "op_Addition")),
                new CodeMatch(i => i.Calls(AccessTools.Method(typeof(PerkSpawner), nameof(PerkSpawner.SpawnPerk)))))
            .ThrowIfInvalid("SwiftArcade's default room perk position has changed.")
            .SetInstructionAndAdvance(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(PerkRoomSpawnPatch), nameof(SpawnRoomPerk))))
            .RemoveInstructions(5)
            .InstructionEnumeration();
    }

    private static Pickup? SpawnRoomPerk(PerkAttribute perk, Room room)
    {
        if (ArcadeGate.Controller?.CanSpawnPerkIn(room.Zone) == false) return null;

        if (room.Zone == FacilityZone.Surface)
        {
            SpawnSurfacePerks(room, perk);
            return null;
        }
        return SpawnPosition(room) is { } position ? PerkSpawner.SpawnPerk(perk, position) : null;
    }

    internal static void SpawnAfterDetonation()
    {
        if (PerkSpawner.PerkSpawnRules is PerkSpawnRulesBasic rules &&
            Room.Get(FacilityZone.Surface).FirstOrDefault(r => r.Name == RoomName.SzExterior) is { } surface)
            SpawnSurfacePerks(surface, PerkManager.GetRandomPerk(rules.Criteria));
    }

    private static void SpawnSurfacePerks(Room room, PerkAttribute perk)
    {
        if (SpawnPosition(room) is { } position) SpawnAndThrow(perk, position);
        if (PerkSpawner.PerkSpawnRules is PerkSpawnRulesBasic rules && SurfaceExitSpawnPosition(room) is { } exit)
            SpawnAndThrow(PerkManager.GetRandomPerk(rules.Criteria), exit);
    }

    private static void SpawnAndThrow(PerkAttribute perk, Vector3 position)
    {
        var body = PerkSpawner.SpawnPerk(perk, position)?.Rigidbody;
        if (body != null) body.AddForce(UnityEngine.Random.insideUnitSphere * 3f);
    }

    internal static Vector3? SpawnPosition(Room room)
    {
        if (room.Zone == FacilityZone.Surface) return SurfaceDropPosition(room.Position);
        if (room.Name is RoomName.HczWaysideIncinerator or RoomName.EzGateB or RoomName.EzCollapsedTunnel or RoomName.Lcz330)
            return EntranceSpawnPosition(room);
        if (room.Name == RoomName.Hcz096)
            return room.Base.transform.TransformPoint(new Vector3(-4.2f, 0.4f, 0f));
        if (room.Base.name.StartsWith("HCZ_Straight_PipeRoom", StringComparison.Ordinal))
            return room.Base.transform.TransformPoint(new Vector3(3.5f, 0.4f, 0f));
        return room.Position + Vector3.up * 2f;
    }

    internal static Vector3? SurfaceExitSpawnPosition(Room room)
    {
        var zone = global::Escape.DefaultEscapeZone;
        var heading = Vector3.ProjectOnPlane(room.Position - zone.center, Vector3.up).normalized;
        return SurfaceDropPosition(zone.center + heading * (Mathf.Max(zone.extents.x, zone.extents.z) + 4f));
    }

    private static Vector3? SurfaceDropPosition(Vector3 position)
    {
        for (int i = 0; i < 33; i++)
        {
            float radius = i == 0 ? 0f : ((i - 1) / 8 + 1) * 2f;
            var probe = position + Quaternion.Euler(0, i * 45, 0) * Vector3.forward * radius;
            if (!Physics.Raycast(probe + Vector3.up * 6f, Vector3.down, out var hit, 14f,
                    FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) || hit.normal.y < .96f) continue;
            var floor = hit.point;
            var drop = floor + Vector3.up * 2f;
            if (Room.GetRoomAtPosition(drop)?.Zone != FacilityZone.Surface ||
                global::Escape.DefaultEscapeZone.Contains(drop) ||
                Physics.CheckCapsule(floor + Vector3.up * .36f, drop, .28f, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore)) continue;
            return drop;
        }
        return null;
    }

    private static Vector3? EntranceSpawnPosition(Room room)
    {
        foreach (var neighbor in room.AdjacentRooms)
        {
            if ((neighbor.Base.MainCoords - room.Base.MainCoords) is not { } gridOffset) continue;
            if (gridOffset.y != 0 || Math.Abs(gridOffset.x) + Math.Abs(gridOffset.z) != 1) continue;
            var offset = Vector3.Scale((Vector3)gridOffset, RoomIdentifier.GridScale);
            var entrance = room.Position + offset * .5f;
            var inward = -offset.normalized;
            var across = Vector3.Cross(Vector3.up, inward) * .3f;
            for (float distance = .9f; distance < 2f; distance += .3f)
            {
                var point = entrance + inward * distance;
                if (!TryClearFloor(room, point, out var floor)) continue;

                if (LevelFloor(point - inward * .35f, floor.y) && LevelFloor(point + across, floor.y) &&
                    LevelFloor(point - across, floor.y))
                    return floor + Vector3.up * .4f;
            }
        }
        return null;
    }

    private static bool TryClearFloor(Room room, Vector3 point, out Vector3 floor) =>
        TryFloor(point, out floor) && Room.GetRoomAtPosition(floor + Vector3.up) == room &&
        !Physics.CheckCapsule(floor + Vector3.up * .36f, floor + Vector3.up * 1.5f, .28f,
            FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore);

    private static bool LevelFloor(Vector3 point, float height) =>
        TryFloor(point, out var floor) && Mathf.Abs(floor.y - height) < .15f;

    private static bool TryFloor(Vector3 point, out Vector3 floor)
    {
        bool hit = Physics.Raycast(point + Vector3.up, Vector3.down, out var surface, 1.75f,
            FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore);
        floor = surface.point;
        return hit && surface.normal.y > .95f;
    }
}

[HarmonyPatch(typeof(Timing), "RunCoroutineInternal")]
internal static class GuardArcadeTimersPatch
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, FieldInfo[]> ActionFields = new();
    private static void Prefix(ref IEnumerator<float> coroutine)
    {
        var controller = ArcadeGate.Controller;
        if (controller == null || controller.Cleaning || coroutine == null) return;
        int epoch = controller.Epoch;
        Type type = coroutine.GetType();
        foreach (var field in ActionFields.GetOrAdd(type, t => t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(f => f.FieldType == typeof(Action)).ToArray()))
        {
            if (field.GetValue(coroutine) is not Action action) continue;
            var handlers = action.GetInvocationList().Cast<Action>().ToArray();
            if (!handlers.Any(h => h.Method.Module.Assembly == typeof(ArcadeCore).Assembly)) continue;
            Action? guarded = null;
            foreach (Action handler in handlers)
            {
                Action original = handler;
                guarded += original.Method.Module.Assembly == typeof(ArcadeCore).Assembly ? new Action(() => { if (controller.IsCurrent(epoch)) original(); }) : original;
            }
            field.SetValue(coroutine, guarded);
        }
        if (type.Assembly == typeof(ArcadeCore).Assembly) coroutine = Guard(coroutine, controller, epoch);
    }
    private static IEnumerator<float> Guard(IEnumerator<float> routine, PerkRoundController controller, int epoch)
    {
        try
        {
            while (controller.IsCurrent(epoch) && routine.MoveNext()) yield return routine.Current;
        }
        finally { routine.Dispose(); }
    }
}

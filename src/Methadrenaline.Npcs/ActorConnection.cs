using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using CentralAuth;
using HarmonyLib;
using InventorySystem.Items.Firearms.Attachments;
using LabApi.Features.Wrappers;
using Interactables.Interobjects;
using Methadrenaline.Server;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.RoleAssign;
using PlayerRoles.Spectating;
using RelativePositioning;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed class ActorConnection : NetworkConnectionToClient
{
    private static int nextConnection = -10000;
    private static readonly AccessTools.FieldRef<PlayerAuthenticationManager, string> ServerSideId =
        AccessTools.FieldRefAccess<PlayerAuthenticationManager, string>("_privUserId");
    private static readonly Action<NetworkConnection, AttachmentsSetupPreference> SendPreference =
        AccessTools.MethodDelegate<Action<NetworkConnection, AttachmentsSetupPreference>>(
            AccessTools.Method(typeof(AttachmentsServerHandler), "ServerReceivePreference"));

    internal ActorConnection() : base(Interlocked.Decrement(ref nextConnection)) { }
    public override string address => "server-npc";
    public override void Send(ArraySegment<byte> segment, int channelId = Channels.Reliable) { }
    protected override void SendToTransport(ArraySegment<byte> segment, int channelId) { }
    public override void Disconnect() { }

    internal static Player Create(int number)
    {
        var model = UnityEngine.Object.Instantiate(NetworkManager.singleton.playerPrefab);
        var hub = model.GetComponent<ReferenceHub>();
        try
        {
            hub.nicknameSync.MyNick = $"[NPC] Unit {number:00}";
            var id = $"local-npc-{number:00}";
            hub.authManager.SyncedUserId = id;
            if (!NetworkServer.AddPlayerForConnection(new ActorConnection(), model))
                throw new InvalidOperationException("The server could not spawn the NPC body.");
            ServerSideId(hub.authManager) = id;
            var player = Player.Get(hub) ?? throw new InvalidOperationException("LabAPI did not create an NPC wrapper.");
            if (!RoundParticipants.Register(player))
                throw new InvalidOperationException("NPC registration failed.");
            player.SetRole(RoleTypeId.Spectator, RoleChangeReason.RemoteAdmin, RoleSpawnFlags.None);
            SendPreference(hub.connectionToClient, new AttachmentsSetupPreference { Weapon = ItemType.GunRevolver });
            return player;
        }
        catch
        {
            AttachmentsServerHandler.PlayerPreferences.Remove(hub);
            if (Player.Get(hub) is { } player) RoundParticipants.Unregister(player);
            NetworkServer.Destroy(model);
            throw;
        }
    }

    internal static void Remove(Player player, bool destroy = true)
    {
        AttachmentsServerHandler.PlayerPreferences.Remove(player.ReferenceHub);
        RoundParticipants.Unregister(player);
        if (destroy && !player.IsDestroyed) NetworkServer.Destroy(player.GameObject);
    }
}

[HarmonyPatch(typeof(NetworkServer), "SpawnObserversForConnection")]
internal static class JoinWorldSnapshot
{
    private static void Prefix()
    {
        List<uint>? destroyed = null;
        foreach (var entry in NetworkServer.spawned)
            if (!entry.Value) (destroyed ??= new List<uint>()).Add(entry.Key);
        if (destroyed == null) return;
        foreach (uint id in destroyed) NetworkServer.spawned.Remove(id);
    }
}

[HarmonyPatch]
internal static class LocalActorAuthentication
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(PlayerAuthenticationManager), "Start");
        yield return AccessTools.Method(typeof(PlayerAuthenticationManager), "FixedUpdate");
    }

    private static bool Prefix(PlayerAuthenticationManager __instance) =>
        __instance.connectionToClient is not ActorConnection;
}

[HarmonyPatch(typeof(CharacterClassManager), "Init", MethodType.Enumerator)]
internal static class ActorLobbyCount
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var mode = typeof(ClientInstanceMode);
        var count = AccessTools.Method(typeof(ReferenceHub), nameof(ReferenceHub.GetPlayerCount), new[] { mode, mode, mode });
        int matches = 0;
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (!instruction.Calls(count)) continue;
            matches++;
            yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ActorLobbyCount), nameof(IncludeActors)));
        }
        if (matches != 1) throw new InvalidOperationException("Lobby player count changed.");
    }

    private static int IncludeActors(int count) => NpcPlugin.Instance?.Service.LobbyCount(count) ?? count;
}

[HarmonyPatch(typeof(RoleAssigner), nameof(RoleAssigner.CheckPlayer))]
internal static class ActorRoundEligibility
{
    private static void Postfix(ReferenceHub __0, ref bool __result)
    {
        if (__0.connectionToClient is ActorConnection)
            __result = __0.roleManager.CurrentRole is SpectatorRole { ReadyToRespawn: true } &&
                Player.Get(__0) is { } player && RoundParticipants.IsRegistered(player);
    }
}

[HarmonyPatch(typeof(ScpTicketsLoader), nameof(ScpTicketsLoader.GetTickets))]
internal static class ActorTicketsGet
{
    private static bool Prefix(ReferenceHub __0, int __1, ref int __result)
    {
        if (__0.connectionToClient is not ActorConnection) return true;
        __result = NpcPlugin.Instance?.Service.GetTickets(__0, __1) ?? __1;
        return false;
    }
}

[HarmonyPatch(typeof(ScpTicketsLoader), nameof(ScpTicketsLoader.ModifyTickets))]
internal static class ActorTicketsChange
{
    private static bool Prefix(ReferenceHub __0, int __1)
    {
        if (__0.connectionToClient is not ActorConnection) return true;
        NpcPlugin.Instance?.Service.ChangeTickets(__0, __1);
        return false;
    }
}

[HarmonyPatch(typeof(FpcMotor), "get_DesiredMove")]
internal static class ActorMovementInput
{
    private delegate bool FindMovementOverride(FpcMotor motor, out Vector3 direction);
    private static readonly FindMovementOverride TryOverride = AccessTools.MethodDelegate<FindMovementOverride>(
        AccessTools.Method(typeof(FpcMotor), "TryGetOverride"));

    private static bool Prefix(FpcMotor __instance, ref Vector3 __result)
    {
        if (!NpcService.Motors.TryGetValue(__instance, out var agent)) return true;
        if (agent.FreezeObservedStatue(__instance))
            __result = Vector3.zero;
        else if (TryOverride(__instance, out __result))
            agent.RageApproach = 1f;
        else
            __result = __instance.MovementLocked || __instance.InputLocked
                ? Vector3.zero : __instance.InputInverted ? -agent.Input : agent.Input;
        return false;
    }
}

[HarmonyPatch(typeof(ElevatorChamber), "UpdateSequence")]
internal static class ActorBoarding
{
    private static readonly Action<FirstPersonMovementModule> RefreshPosition =
        AccessTools.MethodDelegate<Action<FirstPersonMovementModule>>(AccessTools.Method(typeof(FirstPersonMovementModule), "UpdateRelativePosition"));

    private static void Prefix(ElevatorChamber __instance, out bool __state) =>
        __state = __instance.CurSequence == ElevatorChamber.ElevatorSequence.DoorClosing;

    private static void Postfix(ElevatorChamber __instance, bool __state)
    {
        if (!__state || __instance.CurSequence != ElevatorChamber.ElevatorSequence.MovingAway ||
            NpcPlugin.Instance?.Service is not { } service) return;
        var bounds = __instance.WorldspaceBounds;
        foreach (var actor in service.Actors)
        {
            if (actor.Player.RoleBase is not IFpcRole fpc) continue;
            var module = fpc.FpcModule;
            if (module.ModuleReady && (bounds.Contains(module.Position) || module.RelativePosition.WaypointId == __instance.Network_waypointId))
                RefreshPosition(module);
        }
    }
}

[HarmonyPatch(typeof(FpcMotor), "GetFrameMove")]
internal static class ActorFrameMove
{
    private static bool Prefix(FpcMotor __instance, ref Vector3 __result)
    {
        if (!NpcService.Motors.TryGetValue(__instance, out var agent)) return true;
        var module = __instance.MainModule;
        Vector3 move = module.Noclip.IsActive ? Vector3.zero : __instance.MoveDirection * Time.deltaTime;
        if (agent.FreezeObservedStatue(__instance))
            move.x = move.z = 0f;
        else if (agent.MovingCabin(module) is { } cabin)
        {
            var horizontal = Vector3.ClampMagnitude(new Vector3(move.x, 0f, move.z),
                3f * Mathf.Min(1f, agent.Input.magnitude) * Time.deltaTime);
            if (!cabin.WorldspaceBounds.Contains(module.Position + horizontal)) horizontal = Vector3.zero;
            move.x = horizontal.x;
            move.z = horizontal.z;
        }
        else
        {
            if (agent.RageApproach < 1f)
            {
                move.x *= agent.RageApproach;
                move.z *= agent.RageApproach;
            }
            agent.GuardShaftStep(module.Position, ref move);
            agent.GuardPlatformEdge(module, ref move);
            agent.CheckFooting(module, ref move);
        }
        __result = move;
        return false;
    }
}

[HarmonyPatch(typeof(FirstPersonMovementModule), nameof(FirstPersonMovementModule.OnWaypointMoved))]
internal static class ActorCabinRotation
{
    private static void Postfix(FirstPersonMovementModule __instance, Quaternion __2)
    {
        if (__2 != Quaternion.identity && __instance.ModuleReady &&
            NpcService.Motors.TryGetValue(__instance.Motor, out var agent))
            agent.RotateWithCabin(__2);
    }
}

[HarmonyPatch(typeof(FirstPersonMovementModule), "UpdateRelativePosition")]
internal static class ActorRelativePosition
{
    private static void Postfix(FirstPersonMovementModule __instance)
    {
        if (NpcService.Motors.ContainsKey(__instance.Motor))
            __instance.Motor.ReceivedPosition = __instance.RelativePosition;
    }
}

[HarmonyPatch(typeof(FpcMouseLook), nameof(FpcMouseLook.UpdateRotation))]
internal static class ActorLookInput
{
    private static void Prefix(FpcMouseLook __instance, ReferenceHub ____hub)
    {
        if (NpcPlugin.Instance?.Service.Find(____hub) is not { Motor: { } motor } agent) return;
        Quaternion relativeYaw = WaypointBase.GetRelativeRotation(motor.ReceivedPosition.WaypointId,
            Quaternion.Euler(0, agent.Yaw, 0));
        ushort yaw = (ushort)Mathf.RoundToInt(relativeYaw.eulerAngles.y * (65535f / 360f));
        ushort pitch = (ushort)Mathf.RoundToInt(Mathf.InverseLerp(-88f, 88f, agent.Pitch) * 65535f);
        __instance.ApplySyncValues(yaw, pitch);
    }
}

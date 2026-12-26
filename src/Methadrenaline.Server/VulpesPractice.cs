#if SCP_7019
using System;
using System.Linq;
using CommandSystem;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Features.Wrappers;
using MEC;
using Mirror;
using NetworkManagerUtils.Dummies;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace Methadrenaline.Server;

public interface IPracticeNpcProvider
{
    Player Spawn(Action<Player> initialize);
    void Remove(Player player);
}

public static class VulpesPractice
{
    private static Player? target;
    private static Player? shooter;
    private static IPracticeNpcProvider? provider;

    public static IPracticeNpcProvider? Npcs
    {
        get => provider;
        set
        {
            if (provider != value && target is { IsDummy: false }) Stop();
            provider = value;
        }
    }

    public static bool HasNpc => target is { IsDestroyed: false, IsDummy: false };

    internal static bool IsPracticePair(Player attacker, Player victim) => attacker == shooter && victim == target;

    internal static bool Run(ArraySegment<string> args, ICommandSender sender, bool npc, out string response)
    {
        string command = npc ? "md 7019-npc" : "md 7019";
        if (!npc && args.Count == 2 && args.Array![args.Offset + 1].Equals("self", StringComparison.OrdinalIgnoreCase))
            return Become(sender is RemoteAdmin.PlayerCommandSender ra ? Player.Get(ra.ReferenceHub) : null, out response);

        if (args.Count == 2 && args.Array![args.Offset + 1].Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            if (target != null && HasNpc != npc)
            {
                response = $"Use {(npc ? "md 7019" : "md 7019-npc")} stop for the current target.";
                return false;
            }
            Stop();
            response = "Test captain removed.";
            return true;
        }

        response = npc ? "Usage: md 7019-npc test | stop" : "Usage: md 7019 self | test | stop";
        if (args.Count != 2 || !args.Array![args.Offset + 1].Equals("test", StringComparison.OrdinalIgnoreCase)) return false;
        if (npc && provider == null)
        {
            response = "METHADRENALINE NPCs is unavailable.";
            return false;
        }
        response = "An active solo Vanilla or Blackout round with one living human is required.";
        var players = RoundParticipants.All.Where(p => p != target).ToArray();
        if (!Round.IsRoundInProgress || RoundRestarting.RoundRestart.IsRoundRestarting ||
            players.Length != 1 || players[0].IsNpc || !(players[0].IsHuman || players[0].IsTutorial) ||
            ServerPlugin.Instance!.RestrictNavigationItems || Vulpes.IsActive(players[0].ReferenceHub)) return false;
        return Place(players[0], npc, command, out response);
    }

    private static bool Become(Player? player, out string response)
    {
        response = "Use md 7019 self from in-game Remote Admin.";
        if (player == null || player.IsDestroyed || !player.IsReady || player.IsHost || player.IsNpc || player.IsDummy) return false;
        response = "An active Vanilla or Blackout round is required.";
        if (!Round.IsRoundInProgress || RoundRestarting.RoundRestart.IsRoundRestarting ||
            ServerPlugin.Instance!.RestrictNavigationItems) return false;
        if (Vulpes.IsActive(player.ReferenceHub))
        {
            response = "You are already SCP-7019.";
            return true;
        }
        response = "Another player is already SCP-7019.";
        if (Vulpes.HasActive && target == null) return false;

        if (player.Role != RoleTypeId.NtfCaptain)
            player.SetRole(RoleTypeId.NtfCaptain, RoleChangeReason.RemoteAdmin,
                player.IsHuman || player.IsTutorial ? RoleSpawnFlags.AssignInventory : RoleSpawnFlags.All);
        response = "The captain role was blocked.";
        if (player.Role != RoleTypeId.NtfCaptain) return false;
        Stop();
        Vulpes.Assign(player.ReferenceHub);
        if (!Vulpes.IsActive(player.ReferenceHub)) return false;
        response = "You are now SCP-7019.";
        return true;
    }

    private static bool Place(Player player, bool npc, string command, out string response)
    {
        response = "Stand upright on level ground with at least three clear metres ahead.";
        if (!VulpesMovement.TryTargetPosition(player.ReferenceHub, out var position)) return false;
        Stop();
        try
        {
            if (npc)
            {
                target = provider!.Spawn(captain =>
                {
                    captain.SetRole(RoleTypeId.NtfCaptain, RoleChangeReason.RemoteAdmin, RoleSpawnFlags.AssignInventory);
                    captain.Position = position;
                    captain.Rotation = Quaternion.LookRotation(player.Position - position);
                    var module = ((IFpcRole)captain.RoleBase).FpcModule;
                    module.MouseLook.GetSyncValues(module.Motor.ReceivedPosition.WaypointId, out ushort yaw, out ushort pitch);
                    module.MouseLook.ApplySyncValues(yaw, pitch);
                });
            }
            else
            {
                var dummy = DummyUtils.SpawnDummy("Vulpes");
                dummy.authManager.UserId = "ID_Dummy";
                target = Player.Get(dummy)!;
                target.SetRole(RoleTypeId.NtfCaptain, RoleChangeReason.RemoteAdmin, RoleSpawnFlags.None);
                target.Position = position;
            }
            shooter = player;
            var hub = target.ReferenceHub;
            Vulpes.Assign(hub);
            if (!Vulpes.IsActive(hub)) throw new InvalidOperationException("The captain role was blocked.");
            response = $"SCP-7019{(npc ? " NPC" : "")} ready. Use {command} test to reposition or {command} stop to remove.";
            return true;
        }
        catch (Exception ex)
        {
            Stop();
            response = "Could not create test captain: " + ex.Message;
            return false;
        }
    }

    internal static void Joined(PlayerJoinedEventArgs ev)
    {
        if (shooter != null && ev.Player != shooter && !ev.Player.IsNpc && !ev.Player.IsHost) Stop();
    }

    internal static void Left(Player player)
    {
        if (player == target) target = shooter = null;
        else if (player == shooter) Stop();
    }

    internal static void RoleChanged(ReferenceHub hub)
    {
        if (target?.ReferenceHub != hub) return;
        Timing.CallDelayed(0f, () =>
        {
            if (target?.ReferenceHub == hub && !Vulpes.IsActive(hub)) Stop();
        });
    }

    internal static void Stop()
    {
        var captain = target;
        target = null;
        shooter = null;
        if (captain == null || captain.IsDestroyed) return;
        Vulpes.Forget(captain.ReferenceHub);
        if (captain.IsDummy) NetworkServer.Destroy(captain.GameObject);
        else provider?.Remove(captain);
    }
}
#endif

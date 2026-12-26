#if SCP_7019_AUTO_SPAWN
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using Methadrenaline.Server.Core;
using PlayerRoles;
using Random = UnityEngine.Random;

namespace Methadrenaline.Server;

internal static class VulpesWave
{
    private static readonly VulpesWavePolicy<Player> Policy = new(
        p => p is { IsDestroyed: false, Role: RoleTypeId.NtfCaptain },
        Vulpes.HasLivingStatue);

    internal static void Enable()
    {
        ServerEvents.WaveRespawning += Prepare;
        PlayerEvents.ChangingRole += AssignRank;
        ServerEvents.WaveRespawned += Finish;
    }

    private static void Prepare(WaveRespawningEventArgs ev) =>
        Policy.Prepare(ev.IsAllowed && ev.Wave is MtfWave or MiniMtfWave
            ? ev.SpawningPlayers : System.Array.Empty<Player>());

    private static void AssignRank(PlayerChangingRoleEventArgs ev)
    {
        if (!ev.IsAllowed || ev.ChangeReason is not (RoleChangeReason.Respawn or RoleChangeReason.RespawnMiniwave) ||
            ev.NewRole is not (RoleTypeId.NtfPrivate or RoleTypeId.NtfSergeant or RoleTypeId.NtfCaptain or RoleTypeId.NtfSpecialist) ||
            !Policy.TryAssign(ev.Player, out bool captain)) return;
        if (captain) ev.NewRole = RoleTypeId.NtfCaptain;
        else if (ev.NewRole == RoleTypeId.NtfCaptain) ev.NewRole = RoleTypeId.NtfSergeant;
    }

    private static void Finish(WaveRespawnedEventArgs ev)
    {
        if (ev.Wave is not (MtfWave or MiniMtfWave) || Policy.Finish(() => Random.Range(0, 100)) is not { } player) return;
        VulpesPractice.Stop();
        Vulpes.Assign(player.ReferenceHub);
    }

    internal static void Reset() => Policy.Reset();

    internal static void Disable()
    {
        ServerEvents.WaveRespawning -= Prepare;
        PlayerEvents.ChangingRole -= AssignRank;
        ServerEvents.WaveRespawned -= Finish;
        Reset();
    }
}
#endif

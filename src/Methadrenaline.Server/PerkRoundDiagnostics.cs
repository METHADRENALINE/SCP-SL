using System;
using System.Collections.Generic;
using System.Linq;
using CommandSystem;
using HarmonyLib;
using Interactables.Interobjects.DoorUtils;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.WarheadEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using MapGeneration;
using MEC;
using Mirror;
using NetworkManagerUtils.Dummies;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps.Scp079;
using PlayerRoles.PlayableScps.Scp079.Cameras;
using PlayerStatsSystem;
using SwiftArcadeMode.Features;
using SwiftArcadeMode.Features.Game.Modes;
using SwiftArcadeMode.Features.Humans.Perks;
using SwiftArcadeMode.Features.Humans.Perks.Content;
using SwiftArcadeMode.Features.Humans.Perks.Content.Caster;
using SwiftArcadeMode.Features.Humans.Perks.Crafting;
using SwiftArcadeMode.Features.Scoring;
using SwiftArcadeMode.Features.SCPs.Upgrades;
using SwiftArcadeMode.Utils.Deployable;
using SwiftArcadeMode.Utils.Effects;
using SwiftArcadeMode.Utils.Projectiles;
using UserSettings.ServerSpecific;
using UnityEngine;

namespace Methadrenaline.Server;

internal static class PerkRoundDiagnostics
{
    internal static string Run(PerkRoundController controller)
    {
        if (Round.IsRoundInProgress || Player.List.Any(p => !p.IsHost && !p.IsNpc)) return "Perk diagnostics require an empty waiting server.";
        const int expectedPerkCount = 59;
        var checks = new List<string>();
        ReferenceHub? hub = null;
        bool removed = false;
        void Check(string name, bool success) => checks.Add(name + "=" + (success ? "PASS" : "FAIL"));
        try
        {
            for (int cycle = 0; cycle < 3; cycle++)
            {
                controller.Resume();
                Check("enabled_registry_cycle_" + cycle, PerkManager.RegisteredPerks.Count == expectedPerkCount && RecipeManager.All.Count == 5 && GameModeManager.Registry.Count == 0 && ScoringManager.Events.Count > 0 && ServerSpecificSettingsSync.DefinedSettings.Count(PerkRoundController.IsArcadeSetting) == 6);
                int events = ScoringManager.Events.Count;
                controller.Resume();
                Check("enable_idempotent_" + cycle, ScoringManager.Events.Count == events && PerkManager.RegisteredPerks.Count == expectedPerkCount);
                Check("class_perks_absent_cycle_" + cycle, !PerkManager.RegisteredPerks.Values.Any(p => ArcadeContentPolicy.IsExcluded(p.Perk)));
                GameModeManager.Current = new CasterBattle();
                Check("caster_battle_blocked_cycle_" + cycle, GameModeManager.Current == null);
                if (cycle == 0)
                {
                    hub = DummyUtils.SpawnDummy("PerkRoundProbe");
                    var player = Player.Get(hub)!;
                    player.SetRole(RoleTypeId.Tutorial);
                    foreach (Type type in new[] { typeof(Wizard), typeof(Sorcerer), typeof(Warlock), typeof(Druid) })
                    {
                        var stale = new PerkAttribute(type.Name) { Perk = type };
                        Check("class_grants_blocked_" + type.Name, !player.GivePerk(type) && !player.GivePerk(stale) && !player.GetPerkInventory().AddPerk(stale));
                        Check("class_pickups_blocked_" + type.Name, PerkSpawner.SpawnPerk(stale, player.Position) == null);
                    }
                    Check("vanilla_role_preserved", player.Role == RoleTypeId.Tutorial);
                    ProbeLockPicker(player, Check);
                    ProbeComputerUpgrades(player, Check);
                    Check("perk_grant_enabled", player.GivePerk(typeof(Turret)));
                    PerkSpawner.SpawnPerks();
                    Check("perk_pickups_spawn", PerkSpawner.PerkPickups.Count > 0 && PerkSpawner.LightSources.Count > 0);
                    Check("spawned_perks_have_no_classes", PerkSpawner.PerkPickups.Values.All(p => !ArcadeContentPolicy.IsExcluded(p.Perk)));
                    foreach (var room in Room.List.Where(room => room.Base != null))
                    {
                        if (room.Zone == FacilityZone.Surface) continue;
                        if (PerkRoomSpawnPatch.SpawnPosition(room) is not { } spawn)
                        {
                            Check("clear_perk_floor_" + room.Base.name, false);
                            continue;
                        }
                        if (spawn == room.Position + Vector3.up * 2f) continue;
                        Check("clear_perk_floor_" + room.Base.name, Room.GetRoomAtPosition(spawn) == room &&
                            Physics.Raycast(spawn, Vector3.down, out var floor, .7f, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) &&
                            floor.normal.y > .95f && floor.distance > .25f &&
                            !Physics.CheckCapsule(spawn, spawn + Vector3.up, .25f, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore));
                        if (room.Name == MapGeneration.RoomName.Hcz096)
                            Check("scp096_perk_spawn_uses_new_position", Pickup.List.Any(p =>
                                PerkSpawner.PerkPickups.ContainsKey(p.Serial) && (p.Position - spawn).sqrMagnitude < .01f));
                    }
                    ProbePerkRespawn(player, Check);
                    ProbeManualUpgrades(player, Check);
                    ProbeMapSpawns(controller, player, Check);
                    player.AddCustomEffect(new ProbeEffect(() => removed = true));
                    Check("custom_effect_added", CustomEffectManager.Containers[player].ActiveEffects.Count == 1);
                    var spell = new Fireball();
                    spell.Init(new Wizard(player.GetPerkInventory()));
                    new Fireball.Projectile(spell, player.Camera.position + Vector3.up, Quaternion.identity, Vector3.zero, 15, player);
                    Check("projectile_created", ProjectileManager.All.Count > 0);
                    new SummonArcaneGolem.Golem(spell, "PerkRoundProbe Golem", "SAM-ArcaneGolem", player.Role, new Vector3(1, 0.5f, 1), player.Position + Vector3.forward * 2, Quaternion.identity) { Owner = player };
                    Check("deployable_created", DeployableManager.AllDeployables.Count > 0);
                    var tank = new SwiftArcadeMode.Features.SCPs.Upgrades.Content.SCP173.Tank.Tank(player.GetPerkInventory());
                    player.GetPerkInventory().Perks.Add(tank);
                    tank.Init();
                    tank.Progress = 1;
                    Timing.CallDelayed(0.05f, RecipeManager.Enable);
                }
                controller.Suspend();
                Check("disabled_clean_cycle_" + cycle, !controller.Active && PerkManager.Inventories.Count == 0 && PerkSpawner.PerkPickups.Count == 0 && PerkSpawner.LightSources.Count == 0 && ProjectileManager.All.Count == 0 && DeployableManager.AllDeployables.Count == 0 && CustomEffectManager.Containers.Count == 0 && RecipeManager.All.Count == 0 && ScoringManager.Events.Count == 0 && GameModeManager.Current == null && !PerkSpawner.AllowSpawn && !UpgradePathGiver.AllowLeveling && !GameModeManager.Allow && !ServerSpecificSettingsSync.DefinedSettings.Any(PerkRoundController.IsArcadeSetting));
                Check("all_arcade_subscriptions_removed_" + cycle, ArcadeSubscriptions.Count() == 0);
                if (cycle == 0)
                {
                    var player = Player.Get(hub)!;
                    Check("custom_effect_removed", removed);
                    Check("perk_grant_blocked", !player.GivePerk(typeof(Turret)) && PerkManager.Inventories.Count == 0);
                    Check("pickup_spawn_blocked", PerkSpawner.SpawnPerk(PerkManager.GetPerk(typeof(Turret)), Vector3.zero) == null && PerkSpawner.PerkPickups.Count == 0);
                    var command = (ICommand)Activator.CreateInstance(AccessTools.TypeByName("SwiftArcadeMode.Commands.RA.AddPerkCommand"))!;
                    bool result = command.Execute(new ArraySegment<string>(new[] { "turret" }), new RemoteAdmin.PlayerCommandSender(hub), out string response);
                    Check("arcade_command_blocked", !result && response == PerkRoundController.DisabledMessage);
                }
                controller.Suspend();
                Check("disable_idempotent_" + cycle, PerkSpawner.PerkPickups.Count == 0 && !controller.Active);
            }
            Check("other_settings_preserved", ServerSpecificSettingsSync.DefinedSettings.Any(s => s.SettingId == LocalizationService.LanguageSettingId));
            Timing.CallDelayed(0.2f, () => LabApi.Features.Console.Logger.Info("[METHADRENALINE] Deferred arcade callback cancellation: " + (RecipeManager.All.Count == 0 && !controller.Active ? "PASS" : "FAIL")));
        }
        catch (Exception error) { checks.Add("FAIL: " + error); }
        finally
        {
            controller.Reset();
            if (hub != null) NetworkServer.Destroy(hub.gameObject);
        }
        return string.Join("\n", checks);
    }

    private static void ProbeMapSpawns(PerkRoundController controller, Player player, Action<string, bool> check)
    {
        if (!ReferenceHub.TryGetHostHub(out var host))
        {
            check("perk_spawn_event_host_available", false);
            return;
        }
        var surface = Room.Get(FacilityZone.Surface).FirstOrDefault();
        var main = surface == null ? null : PerkRoomSpawnPatch.SpawnPosition(surface);
        var exit = surface == null ? null : PerkRoomSpawnPatch.SurfaceExitSpawnPosition(surface);
        check("surface_main_spawns_two_meters_over_floor", main is { } first && IsSurfaceDrop(first));
        check("surface_exit_spawns_two_meters_over_floor", exit is { } second && IsSurfaceDrop(second));

        int startingCount = PerkSpawner.PerkPickups.Count;
        var damage = new UniversalDamageHandler(1, DeathTranslations.Falldown);
        PlayerDeathEventArgs Death(RoleTypeId role, ReferenceHub? attacker) => new(player.ReferenceHub, attacker,
            damage, role, player.Position, Vector3.zero, Quaternion.identity);
        controller.ScpKilled(Death(RoleTypeId.Scp079, host));
        controller.ScpKilled(Death(RoleTypeId.Scp106, null));
        controller.ScpKilled(Death(RoleTypeId.ClassD, host));
        check("computer_and_non_scp_kills_and_environment_do_not_spawn_perks", PerkSpawner.PerkPickups.Count == startingCount);
        controller.ScpKilled(Death(RoleTypeId.Scp106, host));
        check("scp_kill_spawns_additional_perks", PerkSpawner.PerkPickups.Count > startingCount);

        var beforeClosure = PerkSpawner.PerkPickups.Keys.ToHashSet();
        controller.LightContainmentClosed();
        var afterClosure = NewPickups(beforeClosure);
        check("light_containment_closure_spawns_outside_light", afterClosure.Length > 0 &&
            afterClosure.All(p => Room.GetRoomAtPosition(p.Position)?.Zone != FacilityZone.LightContainment));
        int countAfterClosure = PerkSpawner.PerkPickups.Count;
        controller.LightContainmentClosed();
        check("light_containment_closure_spawns_once", PerkSpawner.PerkPickups.Count == countAfterClosure);

        var beforeDetonation = PerkSpawner.PerkPickups.Keys.ToHashSet();
        var detonated = new WarheadDetonatedEventArgs(host);
        controller.WarheadDetonated(detonated);
        var afterDetonation = NewPickups(beforeDetonation);
        check("warhead_detonation_spawns_two_surface_perks", afterDetonation.Length == 2 &&
            main.HasValue && afterDetonation.Any(p => (p.Position - main.Value).sqrMagnitude < .01f) &&
            exit.HasValue && afterDetonation.Any(p => (p.Position - exit.Value).sqrMagnitude < .01f));
        check("both_surface_perks_receive_the_native_throw", afterDetonation.Length == 2 && afterDetonation.All(p =>
        {
            var body = p.Rigidbody;
            if (body == null || body.isKinematic) return false;
            float force = body.GetAccumulatedForce().sqrMagnitude;
            return force > 0f && force <= 9.01f;
        }));
        controller.WarheadDetonated(detonated);
        check("warhead_detonation_spawns_once", NewPickups(beforeDetonation).Length == afterDetonation.Length);

        Pickup[] NewPickups(HashSet<ushort> prior) => Pickup.List.Where(p =>
            !prior.Contains(p.Serial) && PerkSpawner.PerkPickups.ContainsKey(p.Serial)).ToArray();
        bool IsSurfaceDrop(Vector3 point) => Room.GetRoomAtPosition(point) == surface &&
            Physics.Raycast(point, Vector3.down, out var floor, 2.1f, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) &&
            floor.normal.y > .95f && Mathf.Abs(floor.distance - 2f) < .05f;
    }

    private static void ProbeLockPicker(Player player, Action<string, bool> check)
    {
        var perk = PerkManager.GetPerk("lockpicker");
        check("legendary_lock_picker_in_spawn_pool", perk is { Rarity: Rarity.Legendary } &&
            PerkSpawner.PerkSpawnRules is PerkSpawnRulesBasic rules && rules.Criteria(perk));

        var door = Door.List.FirstOrDefault(door => !door.IsOpened && door.LockReason == DoorLockReason.None &&
            door is not ElevatorDoor && door.Permissions != 0 &&
            door.DoorName is not (LabApi.Features.Enums.DoorName.Hcz079FirstGate or LabApi.Features.Enums.DoorName.Hcz079SecondGate));
        var chamber = Locker.List.Where(locker => locker.Base is MapGeneration.Distributors.PedestalScpLocker)
            .SelectMany(locker => locker.Chambers)
            .FirstOrDefault(chamber => !chamber.IsOpen && chamber.RequiredPermissions != 0);
        var generator = Generator.List.FirstOrDefault(generator => !generator.IsUnlocked && generator.RequiredPermissions != 0);
        if (door == null || !player.GivePerk(typeof(LockPickerPerk)))
        {
            check("lock_picker_open_permissions", false);
            return;
        }

        bool CanOpen()
        {
            var ev = new PlayerInteractingDoorEventArgs(player.ReferenceHub, door.Base, false);
            PlayerEvents.OnInteractingDoor(ev);
            return ev.IsAllowed && ev.CanOpen;
        }

        bool CanOpenLocker(bool allowed = true)
        {
            if (chamber == null) return false;
            var ev = new PlayerInteractingLockerEventArgs(player.ReferenceHub, chamber.Locker.Base, chamber.Base, false)
                { IsAllowed = allowed };
            PlayerEvents.OnInteractingLocker(ev);
            return ev.CanOpen;
        }

        bool CanUnlockGenerator(bool allowed = true)
        {
            if (generator == null) return false;
            var ev = new PlayerUnlockingGeneratorEventArgs(player.ReferenceHub, generator.Base, false)
                { IsAllowed = allowed };
            PlayerEvents.OnUnlockingGenerator(ev);
            return ev.CanOpen;
        }

        check("lock_picker_open_permissions", CanOpen());
        try
        {
            check("lock_picker_opens_scp_locker", CanOpenLocker());
            check("lock_picker_unlocks_generator", CanUnlockGenerator());
            check("lock_picker_keeps_locker_and_generator_vetoes", !CanOpenLocker(false) && !CanUnlockGenerator(false));
            door.Lock(DoorLockReason.Regular079, true);
            check("lock_picker_open_scp_lock", CanOpen());
            door.Lock(DoorLockReason.Isolation, true);
            check("lock_picker_keeps_isolation", !CanOpen());
        }
        finally
        {
            door.Lock(DoorLockReason.Isolation, false);
            door.Lock(DoorLockReason.Regular079, false);
            player.RemovePerk(typeof(LockPickerPerk));
        }
        check("lock_picker_removal_restores_permissions", !CanOpen());
        check("lock_picker_removal_restores_locker_and_generator_permissions", !CanOpenLocker() && !CanUnlockGenerator());
    }

    private static void ProbeComputerUpgrades(Player player, Action<string, bool> check)
    {
        Type recharge = typeof(Scp079Recharge), efficiency = typeof(Scp079Efficiency);
        check("scp079_paths_restricted_to_role", !player.GivePerk(recharge) && !player.GivePerk(efficiency));
        player.SetRole(RoleTypeId.Scp079);
        try
        {
            if (player.RoleBase is not Scp079Role role || !role.SubroutineModule.TryGetSubroutine<Scp079AuxManager>(out var energy) ||
                !role.SubroutineModule.TryGetSubroutine<Scp079CurrentCameraSync>(out var camera))
            {
                check("scp079_native_energy_available", false);
                return;
            }

            var inventory = player.GetPerkInventory();
            var queue = inventory.UpgradeQueue;
            var regenGetter = AccessTools.PropertyGetter(typeof(Scp079AuxManager), "RegenSpeed");
            float Regen() => (float)regenGetter.Invoke(energy, null);
            float baseRegen = Regen(), baseMax = energy.MaxAux;
            for (int i = 0; i < 7; i++) queue.Create(3, new List<UpgradePathAttribute>());

            bool Choose(Type type) => queue.Upgrades.Count > 0 && queue.Choose(
                Array.FindIndex(queue.Upgrades.Peek().Choices, path => path.Perk.Perk == type), out _);

            for (int level = 1; level <= 3; level++)
            {
                float multiplier = 1f + level * .1f;
                check("scp079_recharge_level_" + level, Choose(recharge) && baseRegen > 0 &&
                    Mathf.Abs(Regen() - baseRegen * multiplier) < .001f);
                float factor = (10 - level) / 10f;
                check("scp079_efficiency_level_" + level, Choose(efficiency) && energy.MaxAux == baseMax &&
                    Mathf.Abs(Scp079AuxCostPatch.Cost(100f, camera) - 100f * factor) < .001f);
                CheckCameraCost("scp079_switch_cost_level_" + level, camera, energy, factor, check);
            }
            queue.Create(3, new List<UpgradePathAttribute>());
            check("scp079_no_queued_maxed_paths", queue.Upgrades.Count == 0);
            inventory.RemovePerk(efficiency);
            CheckCameraCost("scp079_full_price_restored", camera, energy, 1f, check);
        }
        finally { player.SetRole(RoleTypeId.Tutorial); }
        check("scp079_paths_cleared_on_role_change", !player.GetPerkInventory().HasPerk(recharge) &&
            !player.GetPerkInventory().HasPerk(efficiency));
    }

    private static void CheckCameraCost(string name, Scp079CurrentCameraSync camera, Scp079AuxManager energy,
        float factor, Action<string, bool> check)
    {
        var cameras = Scp079InteractableBase.AllInstances.OfType<Scp079Camera>().Where(candidate =>
            candidate && candidate.Room && candidate.Room.Zone == MapGeneration.FacilityZone.HeavyContainment &&
            Scp079InteractableBase.TryGetInteractable<Scp079Camera>(candidate.SyncId, out var registered) &&
            registered == candidate).ToArray();
        var setCamera = AccessTools.PropertySetter(typeof(Scp079CurrentCameraSync), nameof(Scp079CurrentCameraSync.CurrentCamera));
        foreach (var origin in cameras)
        {
            setCamera.Invoke(camera, new object[] { origin });
            var target = cameras.FirstOrDefault(candidate =>
                candidate != origin && camera.GetSwitchCost(candidate) > 0 && camera.GetSwitchCost(candidate) < energy.MaxAux);
            if (!target) continue;

            float price = camera.GetSwitchCost(target) * factor;
            // The discounted balance is deliberately too low to pay the original price.
            energy.CurrentAux = price + .01f;
            using var writer = NetworkWriterPool.Get();
            writer.WriteByte(0); // ClientSwitchState.None accompanies a confirmed camera ID.
            writer.WriteUShort(target.SyncId);
            using var reader = NetworkReaderPool.Get(writer.ToArraySegment());
            camera.ServerProcessCmd(reader);
            bool switched = camera.CurrentCamera == target;
            bool paid = Mathf.Abs(energy.CurrentAux - .01f) < .001f;
            check(switched && paid ? name : $"{name} (switched {switched}, balance {energy.CurrentAux:0.###}, price {price:0.###})",
                switched && paid);
            return;
        }
        check($"{name} ({cameras.Length} registered HCZ cameras, no paid route)", false);
    }

    private static void ProbePerkRespawn(Player player, Action<string, bool> check)
    {
        var old = PerkSpawner.PerkPickups.Keys.ToArray();
        var ordinaryItem = Pickup.Create(ItemType.Coin, player.Position);
        try
        {
            int added = PerkRoundController.SpawnPerkWave();
            check("perk_wave_adds_pickups_and_keeps_previous_wave", old.Length > 0 && added > 0 &&
                PerkSpawner.PerkPickups.Count == old.Length + added &&
                old.All(serial => PerkSpawner.PerkPickups.ContainsKey(serial) && PerkSpawner.LightSources.ContainsKey(serial)));
            old = PerkSpawner.PerkPickups.Keys.ToArray();
            int count = PerkRoundController.RespawnPerkPickups();
            check("perk_respawn_replaces_map_pickups", old.Length > 0 && count > 0 &&
                !old.Any(PerkSpawner.PerkPickups.ContainsKey) && !old.Any(PerkSpawner.LightSources.ContainsKey) &&
                PerkSpawner.LightSources.Count == count);
            check("perk_respawn_keeps_ordinary_loot_and_player_perks", ordinaryItem is { IsDestroyed: false } &&
                Pickup.List.Contains(ordinaryItem) && player.GetPerkInventory().HasPerk(typeof(Turret)));
        }
        finally
        {
            if (ordinaryItem is { IsDestroyed: false }) ordinaryItem.Destroy();
        }
    }

    private static void ProbeManualUpgrades(Player player, Action<string, bool> check)
    {
        player.SetRole(RoleTypeId.Scp106);
        try
        {
            var inventory = player.GetPerkInventory();
            var queue = inventory.UpgradeQueue;
            int level = UpgradePathGiver.SCPLevel;
            int xp = UpgradePathGiver.SCPTeamExperience;
            check("manual_scp_upgrade_accounts_for_occupied_perk_slot", inventory.HasPerk(typeof(Turret)) &&
                ScpRoleUpgrades.QueueChoices(player, 5) == 3 && queue.Upgrades.Count == 3);
            queue.Upgrades.Clear();
            player.RemovePerk(typeof(Turret));
            check("manual_scp_upgrade_grants_five_choices", ScpRoleUpgrades.QueueChoices(player, 5) == 5 && queue.Upgrades.Count == 5);
            check("manual_scp_upgrade_accounts_for_pending_choices", ScpRoleUpgrades.QueueChoices(player, 1) == 0 && queue.Upgrades.Count == 5);
            int used = 0;
            while (used < 5 && queue.Choose(0, out _)) used++;
            check("manual_scp_upgrade_five_choices_upgrade_both_branches", used == 5 && queue.Upgrades.Count == 0 &&
                inventory.Perks.OfType<UpgradePathPerkBase>().Count(perk => perk.Maxed) == 2);
            check("manual_scp_upgrade_keeps_team_level_and_xp", UpgradePathGiver.SCPLevel == level && UpgradePathGiver.SCPTeamExperience == xp);
            check("manual_scp_upgrade_skips_maxed_branches", ScpRoleUpgrades.QueueChoices(player, 1) == 0);
        }
        finally { player.SetRole(RoleTypeId.Tutorial); }
    }

    private sealed class ProbeEffect(Action onRemoved) : CustomEffectBase(20)
    {
        public override void Add() { }
        public override void Tick() { }
        public override void Remove() => onRemoved();
    }
}

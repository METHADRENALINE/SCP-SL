using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using LabApi.Features.Wrappers;
using PlayerRoles;
using PlayerRoles.PlayableScps.Scp079;
using PlayerRoles.PlayableScps.Scp079.Cameras;
using PlayerRoles.PlayableScps.Scp079.Pinging;
using PlayerRoles.Subroutines;
using SwiftArcadeMode.Features;
using SwiftArcadeMode.Features.SCPs.Upgrades;
using UnityEngine;

namespace Methadrenaline.Server;

internal abstract class Scp079EnergyPath(PerkInventory inventory) : UpgradePathPerkBase(inventory)
{
    private static readonly Type[] Stages = { typeof(LevelOne), typeof(LevelTwo), typeof(LevelThree) };
    public override Type[] AllUpgrades => Stages;

    internal static int Level<T>(SubroutineBase subroutine) where T : Scp079EnergyPath
    {
        if (ArcadeGate.Controller?.Active != true || subroutine.Role is not Scp079Role role ||
            !role.TryGetOwner(out var hub) || Player.Get(hub) is not { } player || player.RoleBase != role ||
            !PerkManager.Inventories.TryGetValue(player, out var inventory) || inventory.GetPerk(typeof(T)) is not T path)
            return 0;

        return path.Progress + 1;
    }

    public sealed class LevelOne(UpgradePathPerkBase path) : UpgradeBase(path)
    {
        public override string Name => "Level 1";
        public override string Description => ((Scp079EnergyPath)Parent).LevelDescription(10);
    }

    public sealed class LevelTwo(UpgradePathPerkBase path) : UpgradeBase(path)
    {
        public override string Name => "Level 2";
        public override string Description => ((Scp079EnergyPath)Parent).LevelDescription(20);
    }

    public sealed class LevelThree(UpgradePathPerkBase path) : UpgradeBase(path)
    {
        public override string Name => "Level 3";
        public override string Description => ((Scp079EnergyPath)Parent).LevelDescription(30);
    }

    protected abstract string LevelDescription(int percent);
}

[UpgradePath(RoleTypeId.Scp079)]
[Perk("079.Recharge", Rarity.Uncommon, PerkRestriction.SCP)]
internal sealed class Scp079Recharge(PerkInventory inventory) : Scp079EnergyPath(inventory)
{
    public override string PathName => "Rapid recharge";
    public override string PathDescription => "Regenerate AUX power faster. Levels grant +10%, +20%, and +30%.";
    protected override string LevelDescription(int percent) => $"Regenerate AUX {percent}% faster.";
}

[UpgradePath(RoleTypeId.Scp079)]
[Perk("079.Efficiency", Rarity.Uncommon, PerkRestriction.SCP)]
internal sealed class Scp079Efficiency(PerkInventory inventory) : Scp079EnergyPath(inventory)
{
    public override string PathName => "Power efficiency";
    public override string PathDescription => "Spend less AUX on abilities. Levels reduce costs by 10%, 20%, and 30%.";
    protected override string LevelDescription(int percent) => $"Spend {percent}% less AUX.";
}

[HarmonyPatch(typeof(Scp079AuxManager), "get_RegenSpeed")]
internal static class Scp079RechargePatch
{
    private static void Postfix(Scp079AuxManager __instance, ref float __result) =>
        __result *= 1f + Scp079EnergyPath.Level<Scp079Recharge>(__instance) * .1f;
}

[HarmonyPatch]
internal static class Scp079AuxCostPatch
{
    private static readonly Dictionary<MethodBase, MemberInfo> CostSources = FindCostSources();

    private static Dictionary<MethodBase, MemberInfo> FindCostSources()
    {
        var sources = new Dictionary<MethodBase, MemberInfo>();
        void Add(Type type, MemberInfo source, params string[] methods)
        {
            foreach (string method in methods) sources.Add(AccessTools.DeclaredMethod(type, method), source);
        }
        void AddFieldCost(Type type, string readiness) =>
            Add(type, AccessTools.Field(type, "_cost"), readiness, "ServerProcessCmd");

        AddFieldCost(typeof(Scp079BlackoutZoneAbility), "get_ErrorCode");
        AddFieldCost(typeof(Scp079ElevatorStateChanger), "get_ErrorCode");
        AddFieldCost(typeof(Scp079LockdownRoomAbility), "get_ErrorCode");
        AddFieldCost(typeof(Scp079TeslaAbility), "get_IsReady");
        AddFieldCost(typeof(Scp079PingAbility), "get_IsReady");
        Add(typeof(Scp079BlackoutRoomAbility), AccessTools.PropertyGetter(typeof(Scp079BlackoutRoomAbility), "AbilityCost"),
            "get_ErrorCode", "ServerProcessCmd");

        var doorCost = AccessTools.Method(typeof(Scp079DoorAbility), "GetCostForDoor");
        Add(typeof(Scp079DoorAbility), AccessTools.Field(typeof(Scp079DoorAbility), "_lastCost"), "get_IsReady");
        Add(typeof(Scp079DoorStateChanger), doorCost, "ServerProcessCmd");
        Add(typeof(Scp079DoorLockChanger), doorCost, "ServerProcessCmd");
        // The lock's ongoing charge is a cost per tick, after the elapsed-time exponent.
        Add(typeof(Scp079DoorLockChanger), AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime)), "Update");

        var cameraCost = AccessTools.Method(typeof(Scp079CurrentCameraSync), "GetSwitchCost");
        Add(typeof(Scp079CurrentCameraSync), cameraCost, "ServerProcessCmd");
        Add(typeof(Scp079DirectionalCameraSelector), cameraCost, "get_IsReady");
        return sources;
    }

    private static IEnumerable<MethodBase> TargetMethods() => CostSources.Keys;

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var code = instructions.ToList();
        var source = CostSources[original];
        bool integer = source is FieldInfo field ? field.FieldType == typeof(int) : ((MethodInfo)source).ReturnType == typeof(int);
        bool matched = false;
        for (int i = 0; i < code.Count; i++)
        {
            var instruction = code[i];
            yield return instruction;
            if (instruction.opcode != OpCodes.Ldfld && instruction.opcode != OpCodes.Call && instruction.opcode != OpCodes.Callvirt ||
                !Equals(instruction.operand, source)) continue;
            matched = true;
            bool convertsToFloat = integer && i + 1 < code.Count && code[i + 1].opcode == OpCodes.Conv_R4;
            if (convertsToFloat) yield return code[++i];
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Scp079AuxCostPatch),
                integer && !convertsToFloat ? nameof(IntegerCost) : nameof(Cost)));
        }
        if (!matched) throw new InvalidOperationException("SCP-079 AUX cost no longer found in " + original);
    }

    internal static float Cost(float price, SubroutineBase ability)
    {
        int level = Scp079EnergyPath.Level<Scp079Efficiency>(ability);
        return price > 0f && level > 0 ? price * ((10 - level) / 10f) : price;
    }

    private static int IntegerCost(int price, SubroutineBase ability)
    {
        int level = Scp079EnergyPath.Level<Scp079Efficiency>(ability);
        return price > 0 && level > 0 ? (int)(((long)price * (10 - level) + 9) / 10) : price;
    }
}

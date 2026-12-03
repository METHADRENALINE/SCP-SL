using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using CustomPlayerEffects;
using HarmonyLib;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.Scp096Events;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using PlayerRoles;
using PlayerRoles.PlayableScps.Scp096;
using SwiftArcadeMode.Features;
using SwiftArcadeMode.Features.SCPs.Upgrades;

namespace Methadrenaline.Server;

internal static class Scp096Upgrades
{
    internal static void Enable()
    {
        var inventory = new PerkInventory(null);
        Register(new Pursuit(inventory));
        Register(new Outburst(inventory));
        PlayerEvents.ChangedRole += ChangedRole;
        PlayerEvents.Left += Left;
    }

    internal static void Disable()
    {
        PlayerEvents.ChangedRole -= ChangedRole;
        PlayerEvents.Left -= Left;
    }

    private static void ChangedRole(PlayerChangedRoleEventArgs ev)
    {
        if (ev.OldRole == RoleTypeId.Scp096) EndLife(ev.Player);
    }

    private static void Left(PlayerLeftEventArgs ev) => EndLife(ev.Player);

    private static void EndLife(Player player)
    {
        if (!PerkManager.Inventories.TryGetValue(player, out var inventory)) return;
        for (int i = inventory.Perks.Count - 1; i >= 0; i--)
        {
            if (inventory.Perks[i] is not (Pursuit or Outburst)) continue;
            inventory.Perks[i].Remove();
            inventory.Perks.RemoveAt(i);
        }
        var queue = inventory.UpgradeQueue.Upgrades;
        for (int i = queue.Count; i > 0; i--)
        {
            var item = queue.Dequeue();
            if (!Array.Exists(item.Choices, choice => IsShyPath(choice.Perk.Perk))) queue.Enqueue(item);
        }
    }

    internal static bool IsShyPath(Type? type) => type == typeof(Pursuit) || type == typeof(Outburst);

    private static void Register(UpgradePathPerkBase path)
    {
        Type type = path.GetType();
        var perk = type.GetCustomAttribute<PerkAttribute>()!;
        perk.Perk = type;
        perk.Profile = new PerkManager.PerkProfile(perk.Rarity, path.Name, path.Description);
        PerkManager.RegisteredPerks.Add(perk.ID.ToLowerInvariant(), perk);
        var upgrade = type.GetCustomAttribute<UpgradePathAttribute>()!;
        upgrade.Perk = perk;
        UpgradePathManager.RegisteredUpgrades.Add(upgrade);
    }
}

[HarmonyPatch(typeof(UpgradeQueue), nameof(UpgradeQueue.Create))]
internal static class Scp096UpgradeChoices
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var count = AccessTools.PropertyGetter(typeof(List<UpgradePathAttribute>), "Count");
        return new CodeMatcher(instructions)
            .MatchStartForward(new CodeMatch(OpCodes.Callvirt, count))
            .ThrowIfInvalid("UpgradeQueue.Create no longer checks the choice count.")
            .SetInstructionAndAdvance(new CodeInstruction(OpCodes.Ldarg_0))
            .Insert(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Scp096UpgradeChoices), nameof(Available))))
            .InstructionEnumeration();
    }

    private static int Available(List<UpgradePathAttribute> choices, UpgradeQueue queue)
    {
        if (queue.Parent.Role == RoleTypeId.Scp096 && queue.Parent.TryGetPerkInventory(out var inventory))
            choices.RemoveAll(path => inventory.GetPerk(path.Perk.Perk) is UpgradePathPerkBase { Maxed: true });
        return choices.Count;
    }
}

[UpgradePath(RoleTypeId.Scp096)]
[Perk("096.Pursuit", Rarity.Uncommon, PerkRestriction.SCP)]
internal sealed class Pursuit(PerkInventory inventory) : UpgradePathPerkBase(inventory)
{
    public override string PathName => "Pursuit";
    public override string PathDescription => "Run faster while enraged.";
    public override Type[] AllUpgrades => Stages;
    private static readonly Type[] Stages = { typeof(Stride), typeof(Sprint), typeof(Pursuer) };
    private Scp096Role? role;
    private MovementBoost? boost;
    private byte previous, applied;
    private int percent;

    public override void Init()
    {
        role = Player.RoleBase as Scp096Role;
        if (role != null)
        {
            boost = Player.GetEffect<MovementBoost>();
            role.StateController.OnRageUpdate += RageChanged;
            role.StateController.OnAbilityUpdate += AbilityChanged;
        }
        base.Init();
    }

    public override void Remove()
    {
        if (role != null)
        {
            role.StateController.OnRageUpdate -= RageChanged;
            role.StateController.OnAbilityUpdate -= AbilityChanged;
        }
        Restore();
        role = null;
        boost = null;
        base.Remove();
    }

    private void RageChanged(Scp096RageState state) => Apply(state, role!.StateController.AbilityState);
    private void AbilityChanged(Scp096AbilityState state) => Apply(role!.StateController.RageState, state);

    private void SetBonus(int value)
    {
        percent = value;
        if (role != null) Apply(role.StateController.RageState, role.StateController.AbilityState);
    }

    private void Restore()
    {
        if (applied != 0 && boost != null && boost.Intensity == applied && Player.RoleBase == role)
            boost.Intensity = previous;
        applied = 0;
    }

    private void Apply(Scp096RageState rage, Scp096AbilityState ability)
    {
        Restore();
        if (rage != Scp096RageState.Enraged || ability is Scp096AbilityState.Charging or Scp096AbilityState.PryingGate ||
            boost == null || Player.RoleBase != role || boost.Intensity >= percent) return;
        previous = boost.Intensity;
        applied = (byte)percent;
        boost.Intensity = applied;
    }

    public sealed class Stride(UpgradePathPerkBase path) : UpgradeBase(path)
    {
        public override string Name => "Long strides";
        public override string Description => "Gain 8% run speed during rage.";
        public override void Init() => ((Pursuit)Parent).SetBonus(8);
    }
    public sealed class Sprint(UpgradePathPerkBase path) : UpgradeBase(path)
    {
        public override string Name => "Closing in";
        public override string Description => "Increase the rage speed bonus to 14%.";
        public override void Init() => ((Pursuit)Parent).SetBonus(14);
    }
    public sealed class Pursuer(UpgradePathPerkBase path) : UpgradeBase(path)
    {
        public override string Name => "Relentless pursuit";
        public override string Description => "Increase the rage speed bonus to 20%.";
        public override void Init() => ((Pursuit)Parent).SetBonus(20);
    }
}

[UpgradePath(RoleTypeId.Scp096)]
[Perk("096.Outburst", Rarity.Uncommon, PerkRestriction.SCP)]
internal sealed class Outburst(PerkInventory inventory) : UpgradePathPerkBase(inventory)
{
    public override string PathName => "Outburst";
    public override string PathDescription => "Enter rage sooner and stay enraged longer.";
    public override Type[] AllUpgrades => Stages;
    private static readonly Type[] Stages = { typeof(ShortFuse), typeof(LingeringRage), typeof(BreakingPoint) };
    private static readonly AccessTools.FieldRef<Scp096RageCycleAbility, float> Transition =
        AccessTools.FieldRefAccess<Scp096RageCycleAbility, float>("_timeToChangeState");

    public override void Init()
    {
        base.Init();
        Scp096Events.ChangedState += StateChanged;
        Scp096Events.Enraging += Enraging;
    }

    public override void Remove()
    {
        Scp096Events.ChangedState -= StateChanged;
        Scp096Events.Enraging -= Enraging;
        base.Remove();
    }

    private void StateChanged(Scp096ChangedStateEventArgs ev)
    {
        if (ev.Player != Player || ev.State != Scp096RageState.Distressed || Player.RoleBase is not Scp096Role role ||
            !role.SubroutineModule.TryGetSubroutine<Scp096RageCycleAbility>(out var cycle)) return;
        ref float time = ref Transition(cycle);
        time = Math.Min(time, Scp096RageCycleAbility.EnragingTime - (Progress >= 2 ? 1.2f : .6f));
    }

    private void Enraging(Scp096EnragingEventArgs ev)
    {
        if (ev.Player == Player && ev.IsAllowed && Progress >= 1 && ev.InitialDuration < Scp096RageManager.MaxRageTime)
            ev.InitialDuration = Math.Min(Scp096RageManager.MaxRageTime, ev.InitialDuration + (Progress >= 2 ? 4f : 2f));
    }

    public sealed class ShortFuse(UpgradePathPerkBase path) : UpgradeBase(path)
    {
        public override string Name => "Short fuse";
        public override string Description => "Enter rage 0.6 seconds sooner.";
    }
    public sealed class LingeringRage(UpgradePathPerkBase path) : UpgradeBase(path)
    {
        public override string Name => "Lingering rage";
        public override string Description => "Gain 2 seconds of initial rage.";
    }
    public sealed class BreakingPoint(UpgradePathPerkBase path) : UpgradeBase(path)
    {
        public override string Name => "Breaking point";
        public override string Description => "Enter rage 1.2 seconds sooner and gain 4 seconds of initial rage in total.";
    }
}

using System.Collections.Generic;
using System.Linq;
using Interactables;
using Interactables.Interobjects.DoorUtils;
using InventorySystem;
using InventorySystem.Configs;
using LabApi.Features.Wrappers;
using MapGeneration;
using Methadrenaline.Server;
using Scp914;
using SwiftArcadeMode.Features.Humans.Perks.Content;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly HashSet<Agent> knownCardThieves = new();
    private readonly Dictionary<Player, int> cardRevenge = new();
    private FacilityMap.Area? observed914;
    private float refineAgainAt;
    private int refinementCycles;
    private Player? refiningAlly;
    private float checkAllyAt, waitForAllyUntil, lastAllySeenAt;
    private bool triedGear, experimentalRecipe;
    private ItemType lastInput;
    private Pickup? extraOutput;
    private float inspectOutputUntil;
    private ushort consideredAdrenaline, selectedAdrenaline;

    private void ResetRefinementExtras()
    {
        triedGear = experimentalRecipe = false;
        extraOutput = null;
        inspectOutputUntil = 0;
        consideredAdrenaline = selectedAdrenaline = 0;
    }

    internal bool StealsRefinedCards { get; }
    internal bool AvailableToOperate914 => visibleEnemy == null && !Cries.Fleeing(Time.realtimeSinceStartup);
    internal bool RemembersCardThief(Agent other) => knownCardThieves.Contains(other);
    internal void ReactToCardTheft(Player thief, Agent? actor)
    {
        if (companion?.Player == thief) return;
        if (actor != null) knownCardThieves.Add(actor);
        if (Player.IsAlive && random.NextDouble() < .2f + .62f * profile.Boldness - .14f * profile.SelfPreservation)
            cardRevenge[thief] = thief.LifeId;
    }

    internal void ClearCardTheftMemory()
    {
        knownCardThieves.Clear();
        cardRevenge.Clear();
    }

    private bool WantsCardRevenge(Player target) =>
        target.IsAlive && cardRevenge.TryGetValue(target, out int life) && life == target.LifeId;

    private bool TryCardRevenge(float now)
    {
        if (Player.IsDisarmed || visibleEnemy is not { } target || !WantsCardRevenge(target)) return false;
        if (FindGun() != null) return TryCombat(now, allowFlight: false);
        return TryLoot(now, needAccess: false) || VisitKnownArmory(now);
    }

    internal float RefinedCardValue(Pickup pickup) =>
        LootScore(pickup, needAccess: true) + (pickup.Type == ItemType.KeycardO5 ? 40f : 0f);

    internal bool SeesRefinedItem(Pickup item) => SeesPickup(item);

    internal float RefinementPatience() => profile.Range(6f, 11f) + profile.Curiosity * 6f +
        (likesRefining ? 4f : 0f) + (Carries(DoorPermissionFlags.Checkpoints) ? 0f : 6f);

    internal bool AbandonsRefinement(float now) => evacuating || now < threatenUntil || Cries.Fleeing(now);

    internal float MachineInitiative() => profile.Intelligence + profile.Boldness + profile.Range(0f, .8f);

    internal void CollectedRefinement(CardRefinementGroup.Member member, ushort serial, float now)
    {
        if (member.ExtraSource is not null)
        {
            extraOutput = member.ExtraOutput;
            inspectOutputUntil = now + profile.Range(2.4f, 4.2f);
        }
        if (!member.IsCard)
        {
            refineAgainAt = now + profile.Range(24f, 50f);
            return;
        }
        if (Player.Items.Any(item => item.Serial == serial && item.Type == lastInput))
        {
            refineAgainAt = now + profile.Range(24f, 50f);
            return;
        }
        if (++refinementCycles < 5)
        {
            if (refinementCycles > 1 && cardGoal != CardGoal.Checkpoint &&
                random.NextDouble() > AgentFacilityDecision.ContinueRefiningChance(profile.Curiosity, likesRefining,
                    cardGoal == CardGoal.O5 && Player.Items.Any(item => item.Type == ItemType.KeycardFacilityManager)))
                cardGoal = CardGoal.Checkpoint;
            return;
        }
        refinementCycles = 0;
        refineAgainAt = now + 90f;
    }

    internal void EndRefinement(ushort target, float now, bool retry)
    {
        if (retry) refineAgainAt = Mathf.Max(refineAgainAt, now + profile.Range(42f, 72f));
        if (area?.Room.Name == RoomName.Lcz914)
        {
            lastSweep[area] = now;
            searchCorner = null;
            stalledPassage = null;
        }
        if (target == 0 || supplies is not { IsDestroyed: false } pickup || pickup.Serial != target) return;
        CancelSearch();
        supplies = null;
    }

    internal bool WantsRefinement(float now)
    {
        if (Player.IsDestroyed || !Player.IsAlive || !Player.IsHuman || Player.IsDisarmed ||
            Player.Room?.Name != RoomName.Lcz914 || now < refineAgainAt || AbandonsRefinement(now)) return false;
        RefreshCards();
        return RefinementInput(now) != null;
    }

    private bool TryRefine(float now)
    {
        if (area?.Room.Zone != FacilityZone.LightContainment || !Player.IsHuman || Player.IsDisarmed ||
            visibleEnemy != null || grenadePrimed || RoundParticipants.Mode == "hideandseek" ||
            Scp914Controller.Singleton is not { } machine) return false;
        var group = Service.Refinement;
        var member = group.Find(this);
        if (AbandonsRefinement(now)) return false;
        if (TryCollectExtra(now)) return true;
        if (member is { Done: true })
            return member.Collected && area.Room.Name == RoomName.Lcz914 && now >= refineAgainAt &&
                RefinementInput(now) != null &&
                WaitForRefinement(machine, member.Slot, input: true);
        if (member != null && group.IsActive(member) && area.Room.Name == RoomName.Lcz914)
            return WorkWithRefinementGroup(machine, member, now);

        if (area.Room.Name == RoomName.Lcz914) observed914 = area;
        if (observed914 == null && learnedZones.Contains(area.Room.Zone))
            observed914 = Service.Map.At(machine.IntakeChamber.position);
        var destination = observed914;
        if (destination == null || !KnowsRoom(destination) || now < refineAgainAt || RefinementInput(now) == null)
        {
            if (member is { Done: false }) group.Finish(member, now, retry: false);
            return false;
        }

        if (area != destination)
        {
            if (member != null) return false;
            var adjacent = area.Exits.Find(e => KnowsPassage(e) && e.To == destination && !float.IsPositiveInfinity(Passable(e)));
            if (!RefinementChoice.MayDetour(adjacent != null, likesRefining, EscortingForAccess, NeedsClearance())) return false;
            var next = adjacent ?? Service.Map.Route(area, destination, RememberedCost);
            if (next == null || RecentlyFailed(next.Entrance, now)) return false;
            return FollowPassage(next, now, Intent.Objective, now < threatenUntil);
        }

        var joined = group.Join(this, now);
        if (!group.IsActive(joined))
            return WaitForTurn(machine, joined, now);
        return WorkWithRefinementGroup(machine, joined, now);
    }

    private bool WorkWithRefinementGroup(Scp914Controller machine, CardRefinementGroup.Member member, float now)
    {
        var group = Service.Refinement;
        if (group.Phase == CardRefinementGroup.Stage.Collecting)
        {
            bool input = !member.Processed && group.CheckIntake(now);
            if (group.SelectOutput(member, now) is not { } target)
                return WaitForRefinement(machine, member.Slot, collect: true, input: input);
            if (supplies != target) CancelSearch();
            supplies = target;
            lastSeenSupply = target.Position;
            ignoredLoot.Remove(target.Serial);
            lootUntil = now + 2f;
            if (!TryLoot(now, needAccess: member.IsCard, allowAlternative: false))
                return WaitForRefinement(machine, member.Slot, collect: true, input: input);
            return true;
        }

        if (machine.IsUpgrading)
        {
            if (!member.EnteringCycle) return WaitForRefinement(machine, member.Slot);
            if (member.Submitted)
            {
                Set(Intent.Objective, null, quiet: true, aim: machine.OutputChamber.position);
                return true;
            }
            float elapsed = machine.TotalSequenceTime - machine.RemainingCooldown;
            var delta = Player.Position - machine.IntakeChamber.position;
            var bounds = CardRefinementGroup.IntakeHalfSize(machine);
            bool inside = Mathf.Abs(delta.x) < bounds.x * .8f && Mathf.Abs(delta.z) < bounds.z * .8f;
            if (elapsed >= machine.ItemUpgradeTime - .5f || !inside && elapsed >= machine.DoorCloseTime - .28f)
            {
                group.Finish(member, now, retry: true);
                return false;
            }
        }
        else if (member.EnteringCycle && !member.Submitted)
        {
            group.Finish(member, now, retry: true);
            return false;
        }
        if (group.Phase == CardRefinementGroup.Stage.Starting && group.Operator == this)
            return OperateRefiner(machine, member.Slot, now);
        if (group.Phase != CardRefinementGroup.Stage.Gathering || member.Submitted)
            return WaitForRefinement(machine, member.Slot);
        if (!group.CanEnterIntake(member, machine)) return WaitForTurn(machine, member, now);

        var item = RefinementInput(now);
        if (item == null)
        {
            group.Finish(member, now, retry: false);
            return false;
        }
        if (!TryIntakeSpot(machine, member.Slot, out var spot))
        {
            group.Finish(member, now, retry: true);
            return false;
        }
        Vector3 center = machine.IntakeChamber.position;
        Vector3 offset = Player.Position - center;
        Vector3 half = CardRefinementGroup.IntakeHalfSize(machine);
        if (!member.ConsideredEarlyStart && group.Solo &&
            machine.ConfigMode.Value == Scp914Mode.DroppedAndPlayerTeleport && now >= nextObjectiveUse &&
            machine.RemainingCooldown <= 0f && SafeToRefineExtra(now) &&
            InteractableCollider.TryGetCollider(machine, (byte)Scp914InteractCode.ChangeMode, out var knob) &&
            CanSeeControl(knob.transform.position) && machine.KnobSetting == Scp914KnobSetting.Fine &&
            InteractableCollider.TryGetCollider(machine, (byte)Scp914InteractCode.Activate, out var start) &&
            CanReach(start) && !group.HasAgentInIntake(machine))
        {
            if (member.StartBy == 0)
                member.StartBy = random.NextDouble() < .16f + .38f * profile.Intelligence + .18f * profile.Boldness
                    ? now + .85f : -1f;
            if (now < member.StartBy && AgentFacilityDecision.TimeToEnter(Flat(offset).magnitude,
                machine.DoorCloseTime, machine.ItemUpgradeTime, profile.Reaction))
            {
                Set(Intent.Objective, null, aim: ControlAim(start));
                if (!FacingControl(start)) return true;
                if (PressControl(start) && machine.IsUpgrading)
                {
                    member.EnteringCycle = true;
                    nextObjectiveUse = now + .4f;
                    Service.RecordInteraction();
                    Journal?.Emit("npc.914_control", new { activate = true, early = true }, start.transform.position);
                }
            }
            member.ConsideredEarlyStart = true;
        }
        if (Mathf.Abs(offset.x) > half.x * .8f || Mathf.Abs(offset.z) > half.z * .8f)
        {
            Set(Intent.Objective, FacilityMap.Floor(center, out var floor) ? floor : center,
                run: member.EnteringCycle, quiet: !member.EnteringCycle);
            return true;
        }
        if ((!member.EnteringCycle && Flat(spot - Player.Position).sqrMagnitude > .3f) || Mathf.Abs(spot.y - Player.Position.y) > 1.8f)
        {
            Set(Intent.Objective, spot, quiet: true);
            return true;
        }
        lastInput = item.Type;
        bool backup = item is KeycardItem && cards.Exists(c => c != item && (c.Permissions & DoorPermissionFlags.Checkpoints) != 0);
        var extra = item is KeycardItem card ? ChooseExtraInput(card, now) : null;
        if (!item.Base.AllowDropping || Player.DropItem(item) is not { } dropped)
        {
            group.Finish(member, now, retry: true);
            return false;
        }
        if (item is not KeycardItem) triedGear = true;
        experimentalRecipe = !EscortingForAccess && !member.EnteringCycle && extra == null && random.NextDouble() < AgentFacilityDecision.ExperimentChance(group.Solo, backup,
            profile.Curiosity, profile.SelfPreservation) && !Service.Scene.Any(CanSeeTarget);
        group.Submit(member, dropped, now);
        Journal?.Emit("npc.914_submit", new { item = lastInput.ToString(), dropped.Serial, experimentalRecipe, backup }, center);
        if (extra != null)
        {
            if (extra.Serial == selectedAdrenaline) selectedAdrenaline = 0;
            if (Player.DropItem(extra) is { } second)
            {
                if (extra is not KeycardItem) triedGear = true;
                member.ExtraSource = second.Base;
                Journal?.Emit("npc.914_extra", new { item = second.Type.ToString(), second.Serial }, center);
            }
        }
        supplies = null;
        if (member.EnteringCycle)
        {
            Set(Intent.Objective, null, quiet: true, aim: center);
            return true;
        }
        return WaitForRefinement(machine, member.Slot);
    }

    private bool OperateRefiner(Scp914Controller machine, int slot, float now)
    {
        if (!InteractableCollider.TryGetCollider(machine, (byte)Scp914InteractCode.ChangeMode, out var knob))
            return WaitForRefinement(machine, slot);
        bool readable = CanSeeControl(knob.transform.position);
        if (experimentalRecipe && (!Service.Refinement.Solo || Service.Scene.Any(CanSeeTarget))) experimentalRecipe = false;
        var setting = experimentalRecipe ? Scp914KnobSetting.VeryFine : Scp914KnobSetting.Fine;
        bool ready = readable && machine.KnobSetting == setting;
        var control = knob;
        if (ready && !InteractableCollider.TryGetCollider(machine, (byte)Scp914InteractCode.Activate, out control))
            return WaitForRefinement(machine, slot);
        if (!CanReach(control))
        {
            if (FindControlStand(control, now) is not { } stand) return WaitForRefinement(machine, slot);
            Set(Intent.Objective, stand, aim: ControlAim(control));
            return true;
        }
        Set(Intent.Objective, null, quiet: true, aim: ControlAim(control));
        if (readable && now >= nextObjectiveUse && FacingControl(control) && machine.RemainingCooldown <= 0f &&
            (!ready || !Service.Refinement.HasAgentInIntake(machine)))
        {
            if (!PressControl(control)) return true;
            Journal?.Emit("npc.914_control", new { activate = ready, desired = setting.ToString(), actual = machine.KnobSetting.ToString() }, control.transform.position);
            nextObjectiveUse = now + .4f;
            Service.RecordInteraction();
        }
        return true;
    }

    private Vector3 RefinerFront(Scp914Controller machine)
    {
        var center = (machine.IntakeChamber.position + machine.OutputChamber.position) * .5f;
        return Flat(area!.Center - center).normalized;
    }

    private bool WaitForRefinement(Scp914Controller machine, int slot, bool collect = false, bool input = false)
    {
        Vector3 output = input ? machine.IntakeChamber.position : machine.OutputChamber.position;
        Vector3 towardRoom = RefinerFront(machine);
        Vector3 sideways = Vector3.Cross(Vector3.up, towardRoom);
        float sweep = collect ? Mathf.Sin(Time.realtimeSinceStartup * 1.25f + noisePhase) : 0f;
        Vector3 waiting = collect
            ? output + towardRoom * .78f + sideways * (.54f * sweep + .12f * profile.Bias)
            : output + towardRoom * (3.8f + slot / 2 * .7f) + sideways * (slot % 2 == 0 ? -.7f : .7f);
        Vector3 spot = FacilityMap.Floor(waiting - Vector3.up * .8f, out var floor) && Service.Map.At(floor + Vector3.up) == area
            ? floor : Service.Map.Anchor(area!);
        Vector3 aim = new(output.x, spot.y + (collect ? .34f : .9f), output.z);
        if (collect)
        {
            aim -= sideways * (.56f * sweep);
            if (!ClearLine(Player.Camera.position, aim)) aim = output - Vector3.up * .6f;
        }
        Set(Intent.Objective, Flat(spot - Player.Position).sqrMagnitude < (collect ? .16f : .36f) ? null : spot,
            quiet: true, aim: aim);
        return true;
    }

    private bool WaitForTurn(Scp914Controller machine, CardRefinementGroup.Member member, float now)
    {
        if (now >= member.WaitUntil || AbandonsRefinement(now))
        {
            if (!member.Done) Service.Refinement.Finish(member, now, retry: true);
            return false;
        }
        var center = machine.IntakeChamber.position;
        var away = RefinerFront(machine);
        var side = Vector3.Cross(Vector3.up, away);
        var point = center + away * (5.2f + member.Slot / 2 * .7f) + side * (member.Slot % 2 == 0 ? 1f : -1f);
        var hold = FacilityMap.StandingFloor(point, out var floor) && Service.Map.At(floor + Vector3.up) == area &&
            !RecentlyFailed(floor, now) ? floor : Service.Map.Anchor(area!);
        Set(Intent.Objective, Flat(hold - Player.Position).sqrMagnitude < .35f ? null : hold,
            quiet: true, aim: center);
        return true;
    }

    private bool SafeToRefineExtra(float now) =>
        !Player.IsDisarmed && !evacuating && !WarheadWarning && !DecontaminationWarning &&
        visibleEnemy == null && !Cries.Fleeing(now) && now >= threatenUntil && now >= forgetAt &&
        now >= alertUntil && now >= dodgeUntil && now >= healUntil && preparing == 0 &&
        Player.Health >= Player.MaxHealth * .84f;

    private Item? MedicineToRefine(float now)
    {
        if (ActivePerk<Vampire>(Player) != null || HasUsableItem(ItemType.SCP500))
            return null;
        var adrenaline = Player.Items.FirstOrDefault(item => item.Type == ItemType.Adrenaline &&
            item.Base.AllowDropping && item.Base is InventorySystem.Items.Usables.UsableItem { IsUsing: false });
        if (adrenaline == null || !CanLetGoOf(adrenaline)) return null;
        bool medkit = Player.Items.Any(item => item.Type == ItemType.Medkit && !KnowsPizza(item.Serial) &&
            item.Base is InventorySystem.Items.Usables.UsableItem { IsUsing: false, RemainingCooldown: <= 0f });
        var category = UsefulLoot.Category(ItemType.SCP500);
        bool space = category == ItemCategory.None || Player.Items.Count(i => i.Serial != adrenaline.Serial &&
            i.Base.CountsTowardsCategoryLimit && i.Base.Category == category) <
            System.Math.Abs((int)InventoryLimits.GetCategoryLimit(category, Player.ReferenceHub));
        float chance = AgentFacilityDecision.MedicineChance(SafeToRefineExtra(now), medkit, space, profile.Curiosity,
            profile.Intelligence, profile.SelfPreservation);
        if (chance == 0) return null;
        if (consideredAdrenaline != adrenaline.Serial)
        {
            consideredAdrenaline = adrenaline.Serial;
            selectedAdrenaline = random.NextDouble() < chance ? adrenaline.Serial : (ushort)0;
        }
        return selectedAdrenaline == adrenaline.Serial ? adrenaline : null;
    }

    private Item? ChooseExtraInput(KeycardItem card, float now)
    {
        if (cards.Count > 1 && !cards.Exists(c => c.Type == ItemType.KeycardO5))
        {
            var spare = cards.Find(c => c != card && c.Base.AllowDropping && !c.Base.Customizable &&
                c.Type is ItemType.KeycardScientist or ItemType.KeycardResearchCoordinator or ItemType.KeycardJanitor);
            if (spare != null && CanLetGoOf(spare))
            {
                bool protectsAccess = (spare.Permissions & (DoorPermissionFlags.ExitGates | DoorPermissionFlags.Checkpoints)) == 0;
                float chance = AgentFacilityDecision.SpareCardChance(Service.Refinement.Solo, SafeToRefineExtra(now), protectsAccess,
                    cardGoal == CardGoal.O5, profile.Curiosity, profile.SelfPreservation);
                if (random.NextDouble() < chance && !Service.Scene.Any(p => p != Player && CanSeeTarget(p)))
                    return spare;
            }
        }
        return GearToRefine(now);
    }

    private bool TryCollectExtra(float now)
    {
        if (inspectOutputUntil == 0) return false;
        if (now < inspectOutputUntil && area?.Room.Name == RoomName.Lcz914 && SafeToRefineExtra(now) &&
            Scp914Controller.Singleton is { } machine)
        {
            if (extraOutput is not { IsDestroyed: false, IsSpawned: true } item || !SeesPickup(item))
                return WaitForRefinement(machine, 0, collect: true);
            if ((item.Position - machine.OutputChamber.position).sqrMagnitude <= 12f &&
                !item.IsLocked && (!item.IsInUse || searching == item) && Service.Refinement.AllowsLoot(this, item) &&
                MakeRoomFor(item.Type, now, false))
            {
                if (supplies != item) CancelSearch();
                supplies = item;
                lastSeenSupply = item.Position;
                lootUntil = inspectOutputUntil;
                ignoredLoot.Remove(item.Serial);
                if (TryLoot(now, false, allowAlternative: false))
                {
                    if (supplies == null) { inspectOutputUntil = 0; extraOutput = null; }
                    return true;
                }
            }
        }
        if (extraOutput != null && supplies == extraOutput) { CancelSearch(); supplies = null; }
        inspectOutputUntil = 0;
        extraOutput = null;
        return false;
    }

    private Item? GearToRefine(float now)
    {
        if (triedGear || !SafeToRefineExtra(now)) return null;
        if (MedicineToRefine(now) is { } medicine) return medicine;
        var best = FindGun();
        bool escort = EscortingForAccess;
        Item? choice = null;
        float score = 0f;
        foreach (var item in Player.Items)
        {
            if (!item.Base.AllowDropping || !item.Base.AllowHolster || !CanLetGoOf(item) ||
                item.Serial == ActivePerk<NaughtyHunter>(Player)?.CurrentGun) continue;
            float gain = item.Type switch
            {
                ItemType.GunCOM15 or ItemType.GunCOM18 or ItemType.GunFSP9 or ItemType.GunCrossvec => 3f,
                ItemType.GunRevolver when ActivePerk<Sharpshooter>(Player) == null => 2.5f,
                ItemType.GrenadeFlash when !HasUsableItem(ItemType.GrenadeHE) => 2f,
                ItemType.Painkillers when ActivePerk<Vampire>(Player) == null => 1.8f,
                ItemType.Medkit when !KnowsPizza(item.Serial) && ActivePerk<Vampire>(Player) == null &&
                    !HasUsableItem(ItemType.Adrenaline) && Player.Items.Any(i => i != item &&
                        (i.Type == ItemType.SCP500 || i.Type == ItemType.Medkit && !KnowsPizza(i.Serial))) => 1.5f,
                ItemType.ArmorLight or ItemType.ArmorCombat when !Player.IsInventoryFull => 1.3f,
                _ => 0f
            };
            if (gain <= 0f) continue;
            bool gun = item is FirearmItem;
            bool spare = gun ? best != null && item != best : item.Type is ItemType.Medkit or ItemType.GrenadeFlash;
            float chance = RefinementChoice.GearChance(spare, gun, escort, likesRefining,
                profile.Curiosity, profile.Intelligence, profile.SelfPreservation);
            float roll = Preference(item.Type);
            if (roll >= chance) continue;
            float value = gain + chance - roll + (spare ? 1f : 0f);
            if (value > score) (choice, score) = (item, value);
        }
        return choice;
    }

    private bool TryWaitForRefiningPartner(float now)
    {
        if (TryCollectExtra(now)) return true;
        if (area?.Room.Name != RoomName.Lcz914 || Player.IsDisarmed || visibleEnemy != null || evacuating ||
            now < threatenUntil || now < forgetAt || now < refineAgainAt || Cries.Fleeing(now) ||
            Scp914Controller.Singleton is not { } machine || RefinementInput(now) != null)
        {
            refiningAlly = null;
            return false;
        }
        Vector3 input = machine.IntakeChamber.position, output = machine.OutputChamber.position;
        if (refiningAlly == null)
        {
            if (now < checkAllyAt) return false;
            checkAllyAt = now + profile.Range(8f, 16f);
            Player? candidate = null;
            foreach (var ally in Service.Scene)
            {
                if (ally == Player || !ally.IsAlive ||
                    (ally.Faction != Player.Faction && companion?.Player != ally) || Distrust(ally) || !CanSeeTarget(ally)) continue;
                if (Flat(ally.Position - input).sqrMagnitude > 9f && Flat(ally.Position - output).sqrMagnitude > 12f) continue;
                if (!machine.IsUpgrading && ally.CurrentItem is not KeycardItem && ally != partner) continue;
                candidate = ally;
                if (ally == partner) break;
            }
            if (candidate == null || random.NextDouble() >= AgentFacilityDecision.WatchPartnerChance(
                profile.Curiosity, profile.SelfPreservation, candidate == partner, machine.IsUpgrading)) return false;
            refiningAlly = candidate;
            waitForAllyUntil = now + profile.Range(6f, 12f) + (candidate == partner ? 8f : 0f);
            checkAllyAt = waitForAllyUntil + profile.Range(18f, 32f);
            lastAllySeenAt = now;
        }
        bool visible = CanSeeTarget(refiningAlly);
        if (visible) lastAllySeenAt = now;
        if (now >= waitForAllyUntil || now - lastAllySeenAt > 1.8f || visible &&
            Flat(refiningAlly.Position - input).sqrMagnitude > 25f && Flat(refiningAlly.Position - output).sqrMagnitude > 25f)
        {
            refiningAlly = null;
            return false;
        }
        var point = visible ? AimPoint(refiningAlly) : output;
        Vector3? wait = Flat(Player.Position - input).sqrMagnitude < 4f ? Service.Map.Anchor(area) : null;
        Set(Intent.Support, wait, quiet: true, aim: point);
        return true;
    }

    private static bool TryIntakeSpot(Scp914Controller machine, int slot, out Vector3 floor)
    {
        Vector3 center = machine.IntakeChamber.position;
        Vector3 half = CardRefinementGroup.IntakeHalfSize(machine);
        float row = slot < 4 ? -.46f : .46f;
        float column = (slot % 4 - 1.5f) * .42f;
        var offset = half.x >= half.z
            ? new Vector3(column * half.x, 0, row * half.z)
            : new Vector3(row * half.x, 0, column * half.z);
        var point = center + offset;
        return FacilityMap.Floor(point, out floor);
    }

    private KeycardItem? CardToRefine()
    {
        KeycardItem? best = null;
        int bestScore = 0;
        bool cautious = profile.SelfPreservation + profile.Intelligence > 1f;
        bool ambitious = cardGoal == CardGoal.O5 || EscortingForAccess;
        foreach (var card in cards)
        {
            bool reusable = !card.Base.Customizable && card.Base.AllowDropping && card.Type != ItemType.KeycardO5;
            if (!reusable) continue;
            bool expendable = AgentFacilityDecision.MayRefine(reusable, (card.Permissions & DoorPermissionFlags.ExitGates) != 0,
                (card.Permissions & DoorPermissionFlags.Checkpoints) != 0, cautious);
            int cycles = card.Type switch
            {
                ItemType.KeycardFacilityManager or ItemType.KeycardMTFCaptain or ItemType.KeycardChaosInsurgency => 1,
                ItemType.KeycardResearchCoordinator or ItemType.KeycardZoneManager or ItemType.SurfaceAccessPass or
                    ItemType.KeycardContainmentEngineer or ItemType.KeycardMTFOperative => 2,
                ItemType.KeycardScientist or ItemType.KeycardGuard or ItemType.KeycardMTFPrivate => 3,
                ItemType.KeycardJanitor => 4,
                _ => 0
            };
            if (cycles == 0) continue;
            int score = AgentFacilityDecision.RefinementPriority(cycles, ambitious, expendable,
                likesRefining || cardGoal == CardGoal.Gate);
            if (score <= bestScore) continue;
            bestScore = score;
            best = card;
        }
        return best;
    }

    private bool EscortingForAccess => RoundParticipants.IsEscortGuard(Player) ||
        lastPrisoner.HasValue && Service.Scene.Any(p => !p.IsDestroyed && p.IsAlive && p.DisarmedBy == Player);

    private bool NeedsClearance() => RefinementChoice.NeedsClearance(EscortingForAccess,
        cardGoal == CardGoal.Gate, cardGoal == CardGoal.O5, Carries(DoorPermissionFlags.Checkpoints),
        Carries(DoorPermissionFlags.ExitGates), cards.Exists(item => item.Type == ItemType.KeycardO5));

    private Item? RefinementInput(float now)
    {
        if (NeedsClearance() && CardToRefine() is { } card) return card;
        return GearToRefine(now);
    }
}

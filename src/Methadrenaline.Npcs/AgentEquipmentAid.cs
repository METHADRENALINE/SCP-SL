using System.Linq;
using CustomPlayerEffects;
using InventorySystem.Items.Usables;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using SwiftArcadeMode.Features.Humans.Perks.Content;
using UnityEngine;
using NativeUsable = InventorySystem.Items.Usables.UsableItem;
using Tape = InventorySystem.Items.FlamingoTapePlayer.TapeItem;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private ushort defensiveItem;
    private float defendUntil;
    private ushort recoveryItem;
    private float readyWeaponAt;
    private Vector3 recoveryHeading;

    private void MoveDuringTreatment(float now)
    {
        var position = Player.Position;
        if (recoveryItem != 0 && recoveryHeading != Vector3.zero && area != null && !approachLocked &&
            !crossing && !ridingLift && visibleEnemy == null && !evacuating)
        {
            bool wary = now < forgetAt;
            var threat = Flat(memory - position);
            var heading = wary && Vector3.Dot(recoveryHeading, threat.normalized) > .25f
                ? -threat.normalized : recoveryHeading;
            var step = position + heading * 2.2f;
            if (Service.Map.At(step) == area && !RecentlyFailed(step, now) && CanWalkDirect(position, step, false, null) &&
                (!wary || ClearLine(Player.Camera.position, memory + Vector3.up * .5f) ||
                    !ClearLine(step + Vector3.up * .5f, memory + Vector3.up * .5f)))
            {
                recoveryHeading = heading;
                Set(Intent.Wait, step, aim: wary ? memory : null);
                return;
            }
            recoveryHeading = default;
        }
        Set(Intent.Wait, null, quiet: true);
    }

    private void RestoreSidearm(float now)
    {
        if (readyWeaponAt == 0 || now < readyWeaponAt) return;
        if (now > readyWeaponAt + 3f || Player.IsDisarmed || Player.CurrentItem is not (null or KeycardItem) &&
            Player.CurrentItem.Type != ItemType.Medkit)
        {
            readyWeaponAt = 0;
            return;
        }
        if (visibleEnemy != null || crossing || ridingLift || approachLocked || now < healUntil ||
            now < equipUntil || grenadePrimed || preparing != 0 || Player.CurrentItem != null && Player.CurrentItem == carriedMap ||
            Intent is not (Intent.Search or Intent.Explore or Intent.Escape or Intent.Patrol or Intent.Follow or Intent.Escort) ||
            passage?.Door is { TargetState: false } door && (door.transform.position - Player.Position).sqrMagnitude < 16f) return;
        readyWeaponAt = 0;
        if (FindGun(ordinaryOnly: true) is not { } gun || !RoundReady(gun) ||
            !Soldier && now >= forgetAt && random.NextDouble() > .3f + .5f * profile.Boldness) return;
        Equip(gun, now);
        nextMapEquip = Mathf.Max(nextMapEquip, now + 2.5f);
    }

    private bool ReadyToUse(Item item) =>
        item.Base is NativeUsable usable && !usable.IsUsing && usable.RemainingCooldown <= 0f &&
        usable.CanStartUsing && UsableItemsController.GetCooldown(item.Serial, usable,
            UsableItemsController.GetHandler(Player.ReferenceHub)) <= 0f;

    private bool UseSupply(Item item, float now, bool wait)
    {
        bool medicine = wait && item.Type is ItemType.Medkit or ItemType.Adrenaline or ItemType.Painkillers or ItemType.SCP500;
        if (medicine && recoveryItem != item.Serial)
        {
            recoveryItem = item.Serial;
            bool wary = now < forgetAt;
            recoveryHeading = FieldTactics.MoveWhileHealing(walking, wary, profile.SelfPreservation,
                profile.Boldness, random.NextDouble())
                ? Flat(walking ? steeringGoal - Player.Position : Player.Position - memory).normalized
                : default;
        }
        if (!medicine) recoveryItem = 0;
        if (!Equip(item, now))
        {
            if (Player.CurrentItem != item) return false;
            preparing = item.Serial;
        }
        else
        {
            preparing = 0;
            if (item.Base is Tape tape)
            {
                Command(tape.ServerProcessCmd, _ => { });
                nextPreparation = now + 9f;
            }
            else
            {
                if (!ReadyToUse(item)) return false;
                var usable = (NativeUsable)item.Base;
                UsableItemsController.ServerEmulateMessage(item.Serial, StatusMessage.StatusType.Start);
                if (!usable.IsUsing) return false;
                healUntil = now + usable.UseTime + (item.Type == ItemType.SCP1344 ? 6.5f : .2f);
                if (medicine) readyWeaponAt = healUntil + profile.Range(.08f, .44f);
            }
        }
        if (wait) MoveDuringTreatment(now);
        return true;
    }

    private bool TryUseAid(float now, bool cabin = false)
    {
        if (Player.IsDisarmed || grenadePrimed) return false;
        if (ActivePerk<Vampire>(Player) != null) return !cabin && TryCandy(now);
        float missing = 1f - Player.Health / Player.MaxHealth;
        bool arrest = Player.HasEffect<CardiacArrest>();
        bool split = !arrest && !cabin && missing <= 0f && ActivePerk<Mitosis>(Player) != null;
        Item? choice = null;
        float best = 0;
        foreach (var item in Player.Items)
        {
            bool pizza = item.Type == ItemType.Medkit && KnowsPizza(item.Serial);
            float score = item.Type switch
            {
                ItemType.SCP500 when arrest => 15f,
                ItemType.Medkit when arrest => 13f,
                ItemType.Medkit when pizza && PizzaRoom >= 5f => 7f + 4f * profile.Intelligence,
                ItemType.Medkit when pizza && missing < .16f => 0f,
                ItemType.Adrenaline when cabin && Player.ArtificialHealth < 15f => 5f,
                _ when cabin && missing < .16f => 0f,
                ItemType.Medkit => missing > .37f ? 8f : 4f,
                ItemType.Painkillers => missing < .38f || split ? 7f : 4f,
                ItemType.SCP500 when !split => missing > .55f ? 9f : 3f,
                ItemType.Adrenaline => 2f,
                _ => 0f
            };
            if (score <= 0 || !ReadyToUse(item) || !arrest && WouldBacktrack(item.Type)) continue;
            score += Preference(item.Type);
            if (item.Serial == preparing) score += 12f;
            if (score > best) (choice, best) = (item, score);
        }
        if (choice != null) return UseSupply(choice, now, !cabin);
        return !split && !cabin && TryCandy(now);
    }

    private void TryCabinAid(float now)
    {
        if (!Player.IsHuman || Player.IsDisarmed || grenadePrimed || now < healUntil ||
            now < nextCabinAid || pursuit.Active(now) || RoundParticipants.IsCarrier(Player) || RoundParticipants.IsHunter(Player)) return;
        bool hurt = Player.Health < Player.MaxHealth * .7f;
        bool risk = now < alertUntil || now < forgetAt || now < threatenUntil;
        if (preparing == 0 && !hurt &&
            random.NextDouble() > .15f + .45f * profile.SelfPreservation + (risk ? .25f : 0f))
        {
            nextCabinAid = now + 7f;
            return;
        }
        bool used = TryUseAid(now, true);
        if (!used || preparing == 0) nextCabinAid = now + 7f;
    }

    private bool TryPreparation(float now)
    {
        if (now < nextPreparation || grenadePrimed || visibleEnemy != null || now < alertUntil ||
            crossing || approachLocked || WarheadWarning || DecontaminationWarning ||
            RoundParticipants.Mode is "paravoz" or "hideandseek" || Player.Items.Count() == 0) return false;
        if (preparing != 0 && Player.CurrentItem?.Serial == preparing && now < equipUntil) return true;
        nextPreparation = now + profile.Range(4.5f, 10f);
        if ((preparing == 0 || Player.CurrentItem?.Type == ItemType.Medkit) && PreparePizza(now)) return true;
        if (preparing == 0 && HasUsableItem(ItemType.SCP330) &&
            (Player.CurrentItem?.Type == ItemType.SCP330 || random.NextDouble() <
                .14f + .49f * profile.Intelligence + (ActivePerk<TrickOrTreater>(Player) != null ? .32f : 0f)) &&
            TryCandy(now, prepare: true)) return true;
        bool stimulants = Player.GetEffect<CustomPlayerEffects.Scp207>()?.IsEnabled == true ||
            Player.GetEffect<CustomPlayerEffects.AntiScp207>()?.IsEnabled == true;
        bool enhanced = Player.GetEffect<CustomPlayerEffects.Scp1853>()?.IsEnabled == true;
        bool continuing = preparing != 0 && Player.CurrentItem?.Serial == preparing;
        foreach (var item in Player.Items)
        {
            if (continuing && preparing != item.Serial) continue;
            float chance = item.Type switch
            {
                ItemType.SCP1853 when !stimulants && !enhanced && FindGun() != null =>
                    .32f + profile.Boldness * .5f + (now < forgetAt ? .14f : 0f),
                ItemType.AntiSCP207 when !stimulants && !enhanced && Player.Health < Player.MaxHealth =>
                    .18f + profile.SelfPreservation * .5f + .3f * (1f - Player.Health / Player.MaxHealth),
                ItemType.SCP207 when !stimulants && !enhanced && Player.Health > Player.MaxHealth * .7f =>
                    .1f + profile.Boldness * .28f + (Player.StaminaRemaining < .35f ? .36f : 0f) + (now < forgetAt ? .15f : 0f),
                ItemType.SCP1344 when Player.GetEffect<CustomPlayerEffects.Scp1344>()?.IsEnabled != true =>
                    .08f + profile.Curiosity * .24f + (RoundParticipants.BlackoutActive ? .34f : 0f) +
                    (HasUsableItem(ItemType.MicroHID) && !Cries.Careful ? .2f + .24f * profile.Intelligence : 0f),
                ItemType.Scp021J => .25f + profile.Curiosity * .46f,
                ItemType.SCP1507Tape when RoundParticipants.Mode is "plain" or "blackout" => .03f + profile.Curiosity * .08f,
                ItemType.SCP1576 when Player.GetEffect<CustomPlayerEffects.Scp1576>()?.IsEnabled != true &&
                    Service.Scene.Any(p => !p.IsDestroyed && p.IsHuman && !p.IsNpc && p.Faction == Player.Faction &&
                        (p.Position - Player.Position).sqrMagnitude < 64f && CanSeeTarget(p)) => profile.Curiosity * .25f,
                _ => 0f
            };
            if (chance <= 0 || item.Base is not Tape && !ReadyToUse(item) || WouldBacktrack(item.Type) ||
                preparing != item.Serial && random.NextDouble() >= chance) continue;
            if (!UseSupply(item, now, true)) continue;
            if (preparing != 0) nextPreparation = now;
            return true;
        }
        preparing = 0;
        return false;
    }

    private void FinishDefensiveEquip(float now)
    {
        if (now < equipUntil) return;
        var item = Player.CurrentItem;
        if (now >= defendUntil || Player.IsDisarmed || grenadePrimed || item == null ||
            item.Serial != defensiveItem || !UseSupply(item, now, false))
        {
            defensiveItem = preparing = 0;
            return;
        }
        if (preparing == 0)
            defendUntil = healUntil + (item.Type == ItemType.SCP268 ? 2f + 3f * profile.SelfPreservation : 0f);
    }

    private bool ContinueDefense(float now)
    {
        if (defensiveItem == 0) return false;
        var item = Player.CurrentItem;
        if (now >= defendUntil || item == null || item.Serial != defensiveItem || grenadePrimed ||
            preparing != defensiveItem && item.Base is not NativeUsable { IsUsing: true } &&
            item.Base is not InventorySystem.Items.Usables.Scp268 { IsWorn: true })
        {
            if (preparing == defensiveItem) preparing = 0;
            defensiveItem = 0;
            return false;
        }
        Flee(lastObservation, now, visibleEnemy is { Role: PlayerRoles.RoleTypeId.Scp173 } statue ? AimPoint(statue) : null);
        return true;
    }

    private bool TryDefensiveItem(float now, Player target, float meters, float health, bool outnumbered, bool exposed)
    {
        if (ridingLift || crossing || grenadePrimed || !Player.IsHuman || RoundParticipants.IsCarrier(Player)) return false;
        if (Player.GetEffect<Invisible>()?.IsEnabled == true || Player.CurrentItem?.Base is NativeUsable { IsUsing: true })
        {
            Flee(target.Position, now);
            return true;
        }
        if (now < nextModeItem || now < equipUntil) return false;
        Item? choice = null;
        foreach (var item in Player.Items)
        {
            float chance = item.Type switch
            {
                ItemType.SCP268 when ApparentRole(Player, target) != PlayerRoles.RoleTypeId.Scp939 =>
                    AgentEquipmentRules.HatChance(health, outnumbered, exposed, profile.SelfPreservation, Preference(item.Type)),
                ItemType.SCP244a or ItemType.SCP244b when meters is > 5f and < 13f &&
                    !Service.Scene.Any(p => p != Player && !p.IsDestroyed && p.IsAlive &&
                        (p.Position - Player.Position).sqrMagnitude < 49f && !Enemies(Player, p) && CanSeeTarget(p))
                    => .12f + .32f * profile.Curiosity + (outnumbered ? .15f : 0f),
                ItemType.Adrenaline when Player.ArtificialHealth <= 0f && ActivePerk<Vampire>(Player) == null =>
                    .15f + .4f * profile.SelfPreservation + (health < .4f ? .25f : 0f),
                _ => 0f
            };
            if (chance <= 0f || !ReadyToUse(item) || random.NextDouble() >= chance) continue;
            if (choice == null || item.Type is ItemType.SCP268 or ItemType.Adrenaline) choice = item;
            if (item.Type == ItemType.SCP268) break;
        }
        nextModeItem = now + profile.Range(1.7f, 3f);
        if (choice == null) return false;
        if (!Equip(choice, now) && Player.CurrentItem != choice) return false;
        defensiveItem = preparing = choice.Serial;
        defendUntil = now + 1.5f;
        Journal?.Emit("npc.defense", new { item = choice.Type.ToString(), choice.Serial, health, outnumbered, exposed }, target.Position, target);
        return ContinueDefense(now);
    }
}

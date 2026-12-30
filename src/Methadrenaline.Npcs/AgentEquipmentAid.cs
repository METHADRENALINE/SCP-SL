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
    private bool ReadyToUse(Item item) =>
        item.Base is NativeUsable usable && !usable.IsUsing && usable.RemainingCooldown <= 0f &&
        usable.CanStartUsing && UsableItemsController.GetCooldown(item.Serial, usable,
            UsableItemsController.GetHandler(Player.ReferenceHub)) <= 0f;

    private bool UseSupply(Item item, float now, bool wait)
    {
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
            }
        }
        if (wait) Set(Intent.Wait, null, quiet: true);
        return true;
    }

    private bool TryUseAid(float now, bool cabin = false)
    {
        if (ActivePerk<Vampire>(Player) != null || Player.IsDisarmed || grenadePrimed) return false;
        float missing = 1f - Player.Health / Player.MaxHealth;
        var pizzas = ActivePerk<PizzaMan>(Player)?.Pizzas;
        bool split = !cabin && missing <= 0f && ActivePerk<Mitosis>(Player) != null;
        Item? choice = null;
        float best = 0;
        foreach (var item in Player.Items)
        {
            bool pizza = item.Type == ItemType.Medkit && pizzas?.Contains(item.Serial) == true;
            float score = item.Type switch
            {
                ItemType.Medkit when pizza && cabin && Player.ArtificialHealth < 15f => 10f,
                ItemType.Adrenaline when cabin && Player.ArtificialHealth < 15f => 5f,
                _ when cabin && missing < .16f => 0f,
                ItemType.Medkit => missing > .37f ? 8f : 4f,
                ItemType.Painkillers => missing < .38f || split ? 7f : 4f,
                ItemType.SCP500 when !split => missing > .55f ? 9f : 3f,
                ItemType.Adrenaline => 2f,
                _ => 0f
            };
            if (score <= 0 || !ReadyToUse(item)) continue;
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
            now < nextCabinAid || RoundParticipants.IsCarrier(Player) || RoundParticipants.IsHunter(Player)) return;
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
        nextPreparation = now + profile.Range(6f, 13f);
        bool stimulants = Player.GetEffect<CustomPlayerEffects.Scp207>()?.IsEnabled == true ||
            Player.GetEffect<CustomPlayerEffects.AntiScp207>()?.IsEnabled == true;
        bool enhanced = Player.GetEffect<CustomPlayerEffects.Scp1853>()?.IsEnabled == true;
        foreach (var item in Player.Items)
        {
            float chance = item.Type switch
            {
                ItemType.SCP1853 when !stimulants && !enhanced && FindGun() != null => .32f + profile.Boldness * .5f,
                ItemType.AntiSCP207 when !stimulants && !enhanced && Player.Health < Player.MaxHealth => .18f + profile.SelfPreservation * .5f,
                ItemType.SCP207 when !stimulants && !enhanced && Player.Health > Player.MaxHealth * .7f =>
                    .1f + profile.Boldness * .28f + (Player.StaminaRemaining < .25f ? .3f : 0f),
                ItemType.SCP1344 when Player.GetEffect<CustomPlayerEffects.Scp1344>()?.IsEnabled != true =>
                    .08f + profile.Curiosity * .24f + (RoundParticipants.BlackoutActive ? .34f : 0f),
                ItemType.Scp021J => .25f + profile.Curiosity * .46f,
                ItemType.SCP1507Tape when RoundParticipants.Mode is "plain" or "blackout" => .03f + profile.Curiosity * .08f,
                ItemType.SCP1576 when Player.GetEffect<CustomPlayerEffects.Scp1576>()?.IsEnabled != true &&
                    Service.Scene.Any(p => !p.IsDestroyed && p.IsHuman && !p.IsNpc && p.Faction == Player.Faction &&
                        (p.Position - Player.Position).sqrMagnitude < 64f && CanSeeTarget(p)) => profile.Curiosity * .25f,
                _ => 0f
            };
            if (chance <= 0 || item.Base is not Tape && !ReadyToUse(item) ||
                preparing != item.Serial && random.NextDouble() >= chance) continue;
            if (!UseSupply(item, now, true)) continue;
            if (preparing != 0) nextPreparation = now;
            return true;
        }
        preparing = 0;
        return false;
    }

    private bool TryDefensiveItem(float now, Player target, float meters)
    {
        if (ridingLift || crossing || grenadePrimed || !Player.IsHuman || RoundParticipants.IsCarrier(Player)) return false;
        bool hidden = Player.GetEffect<Invisible>()?.IsEnabled == true;
        if (!hidden && now >= nextModeItem)
        {
            foreach (var item in Player.Items)
            {
                float chance = item.Type switch
                {
                    ItemType.SCP268 when target.Role != PlayerRoles.RoleTypeId.Scp939 => .35f + .46f * profile.SelfPreservation,
                    ItemType.SCP244a or ItemType.SCP244b when meters is > 5f and < 13f && !ridingLift &&
                        !Service.Scene.Any(p => p != Player && !p.IsDestroyed && p.IsAlive &&
                            (p.Position - Player.Position).sqrMagnitude < 49f && !Enemies(Player, p) && CanSeeTarget(p))
                        => .12f + .32f * profile.Curiosity,
                    ItemType.Adrenaline when Player.ArtificialHealth <= 0f && ActivePerk<Vampire>(Player) == null => .15f + .4f * profile.SelfPreservation,
                    _ => 0f
                };
                if (chance <= 0f || !ReadyToUse(item) || item.Serial != preparing && random.NextDouble() > chance) continue;
                if (!UseSupply(item, now, false)) continue;
                if (preparing == 0) nextModeItem = now + profile.Range(3f, 6f);
                Flee(target.Position, now);
                return true;
            }
            nextModeItem = now + profile.Range(1.7f, 3f);
        }
        if (!hidden && Player.CurrentItem?.Base is not NativeUsable { IsUsing: true }) return false;
        Flee(target.Position, now);
        return true;
    }
}

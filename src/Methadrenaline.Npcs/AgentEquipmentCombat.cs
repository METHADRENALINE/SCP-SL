using HarmonyLib;
using InventorySystem.Items.Autosync;
using InventorySystem.Items.Jailbird;
using InventorySystem.Items.MicroHID.Modules;
using MarshmallowItem = InventorySystem.Items.MarshmallowMan.MarshmallowItem;
using InventorySystem.Items.Scp1509;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using Mirror;
using PlayerRoles;
using RelativePositioning;
using SwiftArcadeMode.Features.Humans.Perks.Content;
using UnityEngine;
using Utils.Networking;
using Blade = InventorySystem.Items.Scp1509.Scp1509Item;
using Club = InventorySystem.Items.Jailbird.JailbirdItem;
using Micro = InventorySystem.Items.MicroHID.MicroHIDItem;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private static readonly AccessTools.FieldRef<Blade, float> BladeDelay = AccessTools.FieldRefAccess<Blade, float>("_meleeDelay");
    private static readonly AccessTools.FieldRef<Club, float> ClubDelay = AccessTools.FieldRefAccess<Club, float>("_meleeDelay");
    private static readonly AccessTools.FieldRef<Club, float> ClubCharge = AccessTools.FieldRefAccess<Club, float>("_chargeDuration");
    private static readonly AccessTools.FieldRef<Club, float> ClubReady = AccessTools.FieldRefAccess<Club, float>("_chargeReadyTime");
    private MeleeAutoSync? swing;
    private bool chargingClub;
    private float finishSwing;
    private Player? bladeTarget;
    private float bladeRoll, bladeDecisionUntil;
    private float nextTransitWeapon;
    private float microReadyUntil, nextMicroAmbush, markerUntil;
    private Vector3 microBearing, markerPoint;
    private bool lowWindup;
    private string microCue = "vision";

    private bool WindupBelowFace => lowWindup && !Cries.Hunting && !ridingLift && !panelLook.HasValue &&
        Player.CurrentItem?.Base is Micro micro && micro.InputSync.Secondary && !micro.InputSync.Primary &&
        micro.CycleController.Phase == MicroHidPhase.WindingUp;

    private void StartWindup(Micro micro, float now, bool suspected)
    {
        lowWindup = suspected && random.NextDouble() < .18f + .44f * profile.Intelligence + .31f * profile.SelfPreservation;
        Command(micro.InputSync.ServerProcessCmd, writer => writer.WriteByte(2));
        if (!micro.InputSync.Secondary) { lowWindup = false; return; }
        microReadyUntil = Mathf.Max(microReadyUntil, now + 7.5f);
    }

    private bool TryPrepareMicro(float now)
    {
        if (Player.IsDisarmed || Cries.Careful || Cries.Fleeing(now) || ridingLift || now < escapeCommitUntil || now < healUntil ||
            grenadePrimed || swing != null || now < threatenUntil || defensiveItem != 0) return false;
        if (now >= microReadyUntil)
        {
            if (now < nextMicroAmbush) return false;
            bool cry = Cries.Response == CryResponse.Alert && now - lastCry <= 1.6f &&
                (Player.Position - cryOrigin).sqrMagnitude <= 21f * 21f && Mathf.Abs(Player.Position.y - cryOrigin.y) <= 4f;
            if (!cry && (now >= markerUntil || !FieldTactics.NearMarker((markerPoint - Player.Position).sqrMagnitude,
                markerPoint.y - Player.Position.y))) return false;
            nextMicroAmbush = now + profile.Range(8f, 16f);
            if (!HasUsableItem(ItemType.MicroHID)) return false;
            float chance = BeamResponse.PrepareChance(profile.Intelligence, profile.Boldness,
                profile.SelfPreservation, Player.Health / Player.MaxHealth, now - lastShy < 3f);
            if (random.NextDouble() >= FieldTactics.ChargeChance(chance, cry, now - lastShy, now - lastCry)) return false;
            microCue = cry ? "cry" : "visor";
            microBearing = cry ? cryOrigin : markerPoint;
            microReadyUntil = now + profile.Range(6.5f, 8.5f);
        }
        foreach (var item in Player.Items)
        {
            if (item.Base is not Micro micro || micro.BrokenSync.Broken || micro.EnergyManager.Energy < .3f) continue;
            if (micro.InputSync.Primary || !micro.InputSync.Secondary && micro.CycleController.Phase != MicroHidPhase.Standby)
                break;
            if (Equip(item, now) && !micro.InputSync.Secondary && Service.TryAttackSlot())
            {
                fightingWith = item.Serial;
                StartWindup(micro, now, now - lastCry < 7f || now - lastShy < 5f);
                if (micro.InputSync.Secondary)
                    Journal?.Emit("npc.micro", new { windUp = true, cue = microCue, lowWindup, item.Serial }, microBearing);
            }
            var step = Player.Position + Flat(microBearing - Player.Position).normalized * 1.75f;
            bool advance = (microBearing - Player.Position).sqrMagnitude > 64f && CanWalkDirect(Player.Position, step, false, null);
            Set(Intent.Ambush, advance ? step : null, aim: microBearing);
            return true;
        }
        microReadyUntil = 0;
        return false;
    }

    private bool ProtectFromCrossfire(Player other) => !Enemies(Player, other) ||
        Player.Team == Team.FoundationForces && other.Role == RoleTypeId.ClassD && other.IsDisarmed &&
        RoundParticipants.Mode is "plain" or "blackout" && !RoundParticipants.IsCouncilAgent(Player);

    private bool SafeToFire(Player? intended, float distance, ItemType firearm = ItemType.None)
    {
        var eye = Player.Camera;
        var origin = eye.position;
        var forward = eye.forward;
        bool piercing = firearm == ItemType.ParticleDisruptor;
        bool shotgun = firearm == ItemType.GunShotgun;
        if (firearm != ItemType.None && !piercing)
            distance = Mathf.Min(SightRange(), distance + (shotgun ? 18f : 12f));
        float reach = distance + (piercing ? 12f : 1f);
        foreach (var other in Service.Scene)
        {
            if (other == intended || other == Player || other.IsDestroyed || !other.IsAlive || other.Role == RoleTypeId.Scp079) continue;
            var delta = other.Position - origin;
            if (delta.sqrMagnitude > reach * reach) continue;
            float along = Vector3.Dot(delta, forward);
            if (along < -1f || delta.sqrMagnitude - along * along > 16f) continue;
            if (firearm == ItemType.None) delta = AimPoint(other) - origin;
            else
            {
                float height = other.Scale.y;
                delta.y = Mathf.Clamp(along * forward.y, delta.y - .45f * height, delta.y + .65f * height);
            }
            along = Vector3.Dot(delta, forward);
            float lateral = delta.sqrMagnitude - along * along;
            if (shotgun && along > 0f)
            {
                float edge = Mathf.Max(0f, Mathf.Sqrt(Mathf.Max(0f, lateral)) - along * .055f);
                lateral = edge * edge;
            }
            if (!AgentEquipmentRules.SafeLine(distance, along, lateral, profile.SelfPreservation, piercing)
                && CanSeeTarget(other) && ProtectFromCrossfire(other)) return false;
        }
        return true;
    }

    private bool SeesAnotherEnemy(Player target)
    {
        float range = SightRange();
        foreach (var other in Service.Scene)
        {
            if (other == target || other == Player || other.IsDestroyed || !other.IsAlive ||
                (other.Position - Player.Position).sqrMagnitude > range * range || !MayAttack(other)) continue;
            if (other.IsDisarmed && Player.Team == Team.FoundationForces && other.Role == RoleTypeId.ClassD &&
                RoundParticipants.Mode is "plain" or "blackout" && !RoundParticipants.IsCouncilAgent(Player)) continue;
            if (CanSeeTarget(other)) return true;
        }
        return false;
    }

    private bool ChoosesBlade(Player target, float now, float distance, bool outnumbered, bool ready, bool loaded,
        bool held, float health)
    {
        float chance = AgentEquipmentRules.BladeChance(distance, outnumbered, ready, loaded, held, health,
            profile.Boldness, profile.SelfPreservation, profile.Intelligence, Preference(ItemType.SCP1509));
        if (chance == 0f) return false;
        if (bladeTarget != target || now >= bladeDecisionUntil)
        {
            bladeTarget = target;
            bladeRoll = profile.Range(0f, 1f);
            bladeDecisionUntil = now + profile.Range(2f, 3.5f);
        }
        return bladeRoll < chance && (distance <= 2.45f || CanWalkDirect(Player.Position, target.Position, false, null));
    }

    private bool TrySpecialCombat(Player target, float now, Vector3 delta, bool frightened, bool transit = false)
    {
        fightingWith = 0;
        if (Player.IsDisarmed || OwesReply(target) || WantsCardRevenge(target) || !CanSeeTarget(target)) return false;
        if (swing != null)
        {
            if (!transit) Set(Intent.Fight, target.Position, true, aim: AimPoint(target));
            return true;
        }
        float distance = delta.magnitude;
        bool anomaly = LooksLikeScp(target);
        var gun = FindGun(distance, anomaly);
        bool armed = gun != null;
        float health = Player.Health / Player.MaxHealth;
        bool? outnumbered = null;
        bool exposed = frightened || gun == null || !RoundReady(gun);
        bool danger = frightened || !armed || health < .4f || anomaly && distance < 6f && health < .7f ||
            now < threatenUntil && (health < .6f || exposed);
        if (!transit && now < threatenUntil && now >= nextModeItem && now >= equipUntil && health < .8f)
        {
            foreach (var item in Player.Items)
            {
                if (item.Type is not (ItemType.Adrenaline or ItemType.SCP268 or ItemType.SCP244a or ItemType.SCP244b)) continue;
                outnumbered = SeesAnotherEnemy(target);
                break;
            }
        }
        if (!transit && (danger || outnumbered == true))
        {
            if (TryDefensiveItem(now, target, distance, health, outnumbered == true, exposed)) return true;
            if (frightened && (armed || profile.SelfPreservation > .55f) &&
                !(Player.CurrentItem?.Base is Micro activeMicro && activeMicro.InputSync.Secondary)) return false;
        }
        Item? best = null;
        float bestScore = 0f;
        foreach (var item in Player.Items)
        {
            if (transit && distance >= 2.45f && item.Base is Club or Blade or MarshmallowItem) continue;
            float score;
            if (item.Base is Micro micro)
            {
                bool active = micro.InputSync.Primary || micro.InputSync.Secondary;
                bool precharge = anomaly && !transit && !ridingLift && !Cries.Careful && AgentEquipmentRules.ChargeMicro(
                    distance, micro.EnergyManager.Energy, health, profile.Intelligence, Preference(item.Type));
                if (micro.BrokenSync.Broken || micro.EnergyManager.Energy <= 0 ||
                    distance > (precharge || active && anomaly ? 17f : AgentEquipmentRules.MicroRange(profile.Boldness, health, active)) ||
                    !anomaly && armed && !active) continue;
                score = 4f + (anomaly ? 4f : 0f);
            }
            else if (item.Base is MarshmallowItem) score = 10f;
            else if (item.Base is Club or Blade)
            {
                bool club = item.Base is Club;
                if (club && JailbirdDeteriorationTracker.ReceivedStates.TryGetValue(item.Serial, out var wear) &&
                    wear == JailbirdWearState.Broken) continue;
                float reach = armed ? club ? 5.2f : 4.3f : 6f + profile.Boldness * 7f;
                if (distance > reach || anomaly && (armed || profile.Boldness < .56f)) continue;
                score = (club ? 2f : 1.65f) + Preference(item.Type) + profile.Boldness;
                bool ready = !club && Blade.ResurrectStatuses.TryGetValue(item.Serial, out bool canRevive) && canRevive;
                if (ready) score += 1.3f * profile.Intelligence;
                if (gun != null)
                {
                    outnumbered ??= SeesAnotherEnemy(target);
                    if (club ? outnumbered.Value || score < 2.8f + profile.SelfPreservation * .7f :
                        !ChoosesBlade(target, now, distance, outnumbered.Value, ready, !exposed, Player.CurrentItem == item, health)) continue;
                    if (ready) score += 1f;
                }
            }
            else continue;
            if (score > bestScore) (best, bestScore) = (item, score);
        }
        if (best == null) return false;
        fightingWith = best.Serial;
        if (best.Base is Micro)
        {
            microCue = "vision";
            microBearing = target.Position;
        }
        Equip(best, now);
        if (transit) return true;
        float standOff = best.Base is Micro beam ? beam.InputSync.Secondary ? 7f : 3.3f + 1.6f * profile.SelfPreservation : 1.4f;
        Vector3? approach = distance > standOff ? target.Position : null;
        if (best.Base is Micro && distance < standOff - 1.1f)
        {
            var back = Player.Position - Flat(delta).normalized * 2f;
            if (CanWalkDirect(Player.Position, back, false, null)) approach = back;
        }
        if (best.Base is Micro running && (running.InputSync.Secondary || running.InputSync.Primary) &&
            distance <= standOff + 1.1f && !ridingLift)
        {
            if (now >= nextStrafe)
            {
                nextStrafe = now + profile.Range(.68f, 1.34f);
                strafeSide = -strafeSide;
            }
            var forward = Flat(delta).normalized;
            var step = Player.Position + Vector3.Cross(Vector3.up, forward) * (strafeSide * 1.45f)
                - forward * Mathf.Clamp(standOff - distance, 0f, 1.6f);
            if (CanWalkDirect(Player.Position, step, false, null) && ClearLine(step + Vector3.up * .5f, AimPoint(target)))
                approach = step;
        }
        Set(Intent.Fight, approach, distance > standOff + 1f, aim: AimPoint(target));
        return true;
    }

    private bool AttackWithEquipment(float now, float range, Player target, bool transit)
    {
        if (swing != null || grenadePrimed) return true;
        if (OwesReply(target) || WantsCardRevenge(target)) return false;
        var held = Player.CurrentItem;
        if (held == null || held.Serial != fightingWith && held.Base is not MarshmallowItem) return false;
        if (transit && range >= 2.45f && held.Base is MeleeAutoSync or MarshmallowItem) return false;
        if (now < equipUntil) return true;
        if (held.Base is Micro micro)
        {
            if (micro.BrokenSync.Broken || micro.EnergyManager.Energy <= 0f) return false;
            bool charging = micro.InputSync.Secondary;
            if (micro.InputSync.Primary || charging &&
                (micro.CycleController.Phase != MicroHidPhase.WoundUpSustain || range > 9.8f)) return true;
            bool windUp = !transit && !charging && !ridingLift && LooksLikeScp(target) &&
                AgentEquipmentRules.ChargeMicro(range, micro.EnergyManager.Energy, Player.Health / Player.MaxHealth,
                    profile.Intelligence, Preference(held.Type));
            if (range >= 14f && !windUp) return true;
            if (SafeToFire(target, Mathf.Max(charging || windUp ? 10f : 6f, range)) && Service.TryAttackSlot())
            {
                if (windUp) StartWindup(micro, now, target.Role == RoleTypeId.Scp096);
                else Command(micro.InputSync.ServerProcessCmd, writer => writer.WriteByte((byte)(charging ? 3 : 1)));
                attackAfter = now + .3f;
                Journal?.Emit("npc.micro", new { windUp, charging, range, held.Serial }, lookGoal, target);
                if (!windUp)
                {
                    microReadyUntil = 0;
                    Service.RecordFight();
                }
            }
            return true;
        }
        if (held.Base is MarshmallowItem marshmallow)
        {
            if (range < 2.6f && SafeToFire(target, range) && Service.TryAttackSlot())
            {
                Command(marshmallow.ServerProcessCmd, writer => WriteSwing(writer));
                attackAfter = now + profile.Range(.55f, .85f);
                Service.RecordFight();
            }
            return true;
        }
        if (held.Base is not MeleeAutoSync) return false;
        bool charge = !transit && held.Base is Club && range is > 3.1f and < 7f && now >= nextCharge && !ridingLift &&
            CanWalkDirect(Player.Position, target.Position, false, null);
        if ((range < 2.45f || charge) && SafeToFire(target, range) && Service.TryAttackSlot())
            StartMelee(held, now, charge);
        return true;
    }

    private void StartMelee(Item? item, float now, bool charge)
    {
        if (swing != null || item?.Base is not MeleeAutoSync melee || !Equip(item, now)) return;
        if (melee is Club club)
        {
            if (club.MovementOverrideActive) return;
            if (charge)
            {
                nextCharge = now + profile.Range(3f, 6f);
                if (random.NextDouble() > .35f + .5f * profile.Boldness) return;
            }
            Command(club.ServerProcessCmd, w => w.WriteByte((byte)(charge
                ? JailbirdMessageType.ChargeLoadTriggered : JailbirdMessageType.AttackTriggered)));
            finishSwing = now + (charge ? Mathf.Max(ClubCharge(club), ClubReady(club)) : ClubDelay(club));
        }
        else if (melee is Blade blade)
        {
            Command(blade.ServerProcessCmd, w => w.WriteByte((byte)Scp1509MessageType.AttackTriggered));
            finishSwing = now + BladeDelay(blade);
        }
        else return;
        Journal?.Emit("npc.melee", new { item = item.Type.ToString(), item.Serial, charge, delay = finishSwing - now }, lookGoal, visibleEnemy);
        chargingClub = charge;
        swing = melee;
        attackAfter = finishSwing;
    }

    private void WriteSwing(NetworkWriter writer)
    {
        writer.WriteRelativePosition(new RelativePosition(Player.Position));
        writer.WriteQuaternion(Player.Camera.rotation);
    }

    private void FinishMelee(float now)
    {
        var melee = swing;
        if (melee == null || melee != Player.CurrentItem?.Base) { swing = null; return; }
        var target = visibleEnemy;
        bool valid = target != null && MayAttack(target) && CanSeeTarget(target) && !Player.IsDisarmed;
        if (chargingClub && melee is Club club)
        {
            if (valid && now < finishSwing) return;
            chargingClub = false;
            bool clear = valid && Vector3.Dot(Player.Camera.forward, (AimPoint(target!) - Player.Camera.position).normalized) > .94f &&
                CanWalkDirect(Player.Position, target!.Position, false, null) && SafeToFire(target, 7f);
            Command(club.ServerProcessCmd, w => w.WriteByte((byte)(clear
                ? JailbirdMessageType.ChargeStarted : JailbirdMessageType.ChargeFailed)));
            if (!club.MovementOverrideActive)
            {
                if (clear) Command(club.ServerProcessCmd, w => w.WriteByte((byte)JailbirdMessageType.ChargeFailed));
                swing = null;
                return;
            }
            finishSwing = now + ClubCharge(club);
            return;
        }
        if (now < finishSwing && !(melee is Club { MovementOverrideActive: true } && melee.AnyDetected)) return;
        swing = null;
        Command(melee.ServerProcessCmd, writer =>
        {
            writer.WriteByte(melee.AttackPreformedByte);
            WriteSwing(writer);
            writer.WriteByte(0);
        });
        Service.RecordFight();
        attackAfter = now + profile.Range(.5f, .73f);
    }

    private void UpdateEquipment(float now)
    {
        if (!Player.IsHuman) return;
        if (defensiveItem != 0 && preparing == defensiveItem) FinishDefensiveEquip(now);
        if (swing != null) FinishMelee(now);
        if (Player.CurrentItem?.Base is Micro micro && (micro.InputSync.Primary || micro.InputSync.Secondary))
        {
            bool waiting = BeamResponse.KeepCharge(micro.InputSync.Secondary, micro.InputSync.Primary,
                Cries.Careful || Cries.Fleeing(now), microReadyUntil, now, micro.EnergyManager.Energy >= .3f);
            if (Player.IsDisarmed || !waiting && (visibleEnemy is not { } target || !MayAttack(target) || !CanSeeTarget(target) ||
                Vector3.Dot(Player.Camera.forward, (AimPoint(target) - Player.Camera.position).normalized) < .85f ||
                !SafeToFire(target, micro.InputSync.Secondary ? 10f : 6f)) ||
                micro.BrokenSync.Broken || micro.EnergyManager.Energy <= 0f || micro.ItemSerial != fightingWith && !ridingLift ||
                micro.CycleController.Phase == MicroHidPhase.WoundUpSustain && micro.CycleController.CurrentPhaseElapsed > 4f)
                Command(micro.InputSync.ServerProcessCmd, writer => writer.WriteByte(0));
        }
        if (now < nextReload || Player.IsDisarmed || visibleEnemy != null || now < threatenUntil || now < equipUntil ||
            now < alertUntil || crossing || grenadePrimed || Cries.Fleeing(now)) return;
        nextReload = now + profile.Range(1.5f, 3f);
        if (Player.CurrentItem is not FirearmItem gun || !AmmoAvailable(gun) || !gun.CanReload ||
            gun.Serial == ActivePerk<NaughtyHunter>(Player)?.CurrentGun) return;
        bool fast = ActivePerk<FastHands>(Player) != null;
        bool stocked = fast || ActivePerk<Resupplier>(Player) != null;
        if (FieldTactics.ShouldReload(gun.StoredAmmo, gun.MaxAmmo, profile.SelfPreservation,
            (stocked || Soldier && walking) && now >= forgetAt && !evacuating, profile.Intelligence))
        {
            gun.Reload();
            if (fast) nextReload = now + 1f;
        }
    }
}

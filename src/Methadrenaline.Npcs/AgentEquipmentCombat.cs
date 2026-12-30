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

    private bool SafeToFire(Player? intended, float distance, bool piercing = false)
    {
        var eye = Player.Camera;
        var origin = eye.position;
        var forward = eye.forward;
        float reach = distance + (piercing ? 12f : 1f);
        foreach (var other in Service.Scene)
        {
            if (other == intended || other == Player || other.IsDestroyed || !other.IsAlive || other.Role == RoleTypeId.Scp079) continue;
            var delta = other.Position - origin;
            if (delta.sqrMagnitude > reach * reach) continue;
            delta = AimPoint(other) - origin;
            float along = Vector3.Dot(delta, forward);
            if (!AgentEquipmentRules.SafeLine(distance, along, delta.sqrMagnitude - along * along, profile.SelfPreservation, piercing)
                && !Enemies(Player, other) && CanSeeTarget(other)) return false;
        }
        return true;
    }

    private bool TrySpecialCombat(Player target, float now, Vector3 delta, bool frightened)
    {
        fightingWith = 0;
        if (Player.IsDisarmed || OwesReply(target) || WantsCardRevenge(target) || !CanSeeTarget(target)) return false;
        if (swing != null)
        {
            Set(Intent.Fight, target.Position, true, aim: AimPoint(target));
            return true;
        }
        float distance = delta.magnitude;
        bool anomaly = LooksLikeScp(target);
        bool armed = FindGun(distance, anomaly) != null;
        if (frightened || !armed || Player.Health < Player.MaxHealth * .4f)
        {
            if (TryDefensiveItem(now, target, distance)) return true;
            if (frightened && (armed || profile.SelfPreservation > .55f)) return false;
        }
        Item? best = null;
        float bestScore = 0f;
        foreach (var item in Player.Items)
        {
            float score;
            if (item.Base is Micro micro)
            {
                bool active = micro.InputSync.Primary || micro.InputSync.Secondary;
                if (micro.BrokenSync.Broken || micro.EnergyManager.Energy <= 0 ||
                    distance > AgentEquipmentRules.MicroRange(profile.Boldness, Player.Health / Player.MaxHealth, active) ||
                    !anomaly && armed && !active) continue;
                score = 4f + (anomaly ? 4f : 0f);
            }
            else if (item.Base is MarshmallowItem) score = 10f;
            else if (item.Base is Club or Blade)
            {
                bool club = item.Base is Club;
                if (club && JailbirdDeteriorationTracker.ReceivedStates.TryGetValue(item.Serial, out var wear) &&
                    wear == JailbirdWearState.Broken) continue;
                float reach = armed ? club ? 5.2f : 2.45f : 6f + profile.Boldness * 7f;
                if (distance > reach || anomaly && (armed || profile.Boldness < .56f)) continue;
                score = (club ? 2f : 1.65f) + Preference(item.Type) + profile.Boldness;
                if (item.Base is Blade && Blade.ResurrectStatuses.TryGetValue(item.Serial, out bool ready) && ready)
                    score += 1.3f * profile.Intelligence;
                if (armed && score < 2.8f + profile.SelfPreservation * .7f) continue;
            }
            else continue;
            if (score > bestScore) (best, bestScore) = (item, score);
        }
        if (best == null) return false;
        fightingWith = best.Serial;
        Equip(best, now);
        float standOff = best.Base is Micro beam ? beam.InputSync.Secondary ? 8f : 4.3f : 1.4f;
        Vector3? approach = distance > standOff ? target.Position : null;
        if (best.Base is Micro && distance < standOff - 1.1f)
        {
            var back = Player.Position - Flat(delta).normalized * 2f;
            if (CanWalkDirect(Player.Position, back, false, null)) approach = back;
        }
        Set(Intent.Fight, approach, distance > standOff + 1f, aim: AimPoint(target));
        return true;
    }

    private bool AttackWithEquipment(float now, float range, Player target)
    {
        if (swing != null || grenadePrimed) return true;
        if (OwesReply(target) || WantsCardRevenge(target)) return false;
        var held = Player.CurrentItem;
        if (held == null || held.Serial != fightingWith && !ridingLift && held.Base is not MarshmallowItem) return false;
        if (now < equipUntil) return true;
        if (held.Base is Micro micro)
        {
            if (micro.BrokenSync.Broken || micro.EnergyManager.Energy <= 0f) return false;
            bool charging = micro.InputSync.Secondary;
            if (micro.InputSync.Primary || range >= 14f || charging &&
                (micro.CycleController.Phase != MicroHidPhase.WoundUpSustain || range > 9.8f)) return true;
            bool windUp = !charging && !ridingLift && LooksLikeScp(target) &&
                AgentEquipmentRules.ChargeMicro(range, micro.EnergyManager.Energy, Player.Health / Player.MaxHealth,
                    profile.Intelligence, Preference(held.Type));
            if (SafeToFire(target, Mathf.Max(charging || windUp ? 10f : 6f, range)) && Service.TryAttackSlot())
            {
                Command(micro.InputSync.ServerProcessCmd, writer => writer.WriteByte((byte)(windUp ? 2 : charging ? 3 : 1)));
                attackAfter = now + .3f;
                Journal?.Emit("npc.micro", new { windUp, charging, range, held.Serial }, lookGoal, target);
                if (!windUp) Service.RecordFight();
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
        bool charge = held.Base is Club && range is > 3.1f and < 7f && now >= nextCharge && !ridingLift &&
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
        if (swing != null) FinishMelee(now);
        if (Player.CurrentItem?.Base is Micro micro && (micro.InputSync.Primary || micro.InputSync.Secondary))
        {
            if (visibleEnemy is not { } target || Player.IsDisarmed || !MayAttack(target) || !CanSeeTarget(target) ||
                micro.BrokenSync.Broken || micro.EnergyManager.Energy <= 0f || micro.ItemSerial != fightingWith && !ridingLift ||
                Vector3.Dot(Player.Camera.forward, (AimPoint(target) - Player.Camera.position).normalized) < .85f ||
                micro.CycleController.Phase == MicroHidPhase.WoundUpSustain && micro.CycleController.CurrentPhaseElapsed > 4f ||
                !SafeToFire(target, micro.InputSync.Secondary ? 10f : 6f))
                Command(micro.InputSync.ServerProcessCmd, writer => writer.WriteByte(0));
        }
        if (now < nextReload || Player.IsDisarmed || visibleEnemy != null || now < threatenUntil || now < equipUntil) return;
        nextReload = now + profile.Range(1.5f, 3f);
        if (Player.CurrentItem is FirearmItem gun && AmmoAvailable(gun) &&
            gun.StoredAmmo < gun.MaxAmmo * (.3f + .45f * profile.SelfPreservation) && gun.CanReload)
            gun.Reload();
    }
}

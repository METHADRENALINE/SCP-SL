using System.Linq;
using CustomPlayerEffects;
using InventorySystem.Items.Usables;
using Methadrenaline.Server;
using Methadrenaline.Server.Core;
using UnityEngine;
using NativeUsable = InventorySystem.Items.Usables.UsableItem;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private int actionLife = -1;
    private float nextTrack, nextMusicCue, nextModeItem, modeItemUntil;

    private bool ThinkRoundActions(float now, string mode)
    {
        if (!Player.IsHuman || Player.IsDisarmed) return false;
        if (ContinueDefense(now)) return true;
        if (mode == "escort") return visibleEnemy == null && TryHeal(now);
        if (mode is not ("hideandseek" or "paravoz")) return false;
        if (actionLife != Player.LifeId)
        {
            actionLife = Player.LifeId;
            nextTrack = now + profile.Range(22f, 85f);
            nextModeItem = nextMusicCue = modeItemUntil = 0;
        }

        if (mode == "hideandseek")
        {
            if (RoundParticipants.IsHunter(Player) || grenadePrimed) return false;
            if (visibleEnemy == null)
                return TryLoot(now, false);
            if (!RoundParticipants.HuntStarted || now < observationStart) return false;
            if (searching != null) CancelSearch();
            supplies = null;
            if (Player.GetEffect<Invisible>()?.IsEnabled != true && now >= modeItemUntil &&
                !TryModeItem(ItemType.SCP268, now, .55f + profile.SelfPreservation * .4f)) return false;
            hideout = null;
            triedClimbing = false;
            Flee(visibleEnemy.Position, now);
            return true;
        }

        if (RoundParticipants.IsCarrier(Player))
        {
            if (now >= nextTrack && visibleEnemy == null)
            {
                nextTrack = now + profile.Range(48f, 145f);
                if (random.NextDouble() < .18f + .65f * profile.Curiosity && RoundParticipants.NextCarrierTrack(Player))
                    Service.RecordInteraction();
            }
            return false;
        }
        if (visibleEnemy == null)
        {
            if (now >= nextMusicCue) ListenForCarrier(now);
            if (TryHeal(now)) return true;
        }
        if (RoundParticipants.IsCarrierHunter(Player) || Player.Health < Player.MaxHealth * .55f || searching != null)
            return false;
        bool nearby = visibleEnemy != null || now < forgetAt && (memory - Player.Position).sqrMagnitude < 24f * 24f;
        if (now >= modeItemUntil && (!nearby || !TryModeItem(ItemType.SCP207, now, .38f + .5f * profile.Boldness)))
            return false;
        Flee(visibleEnemy?.Position ?? memory, now);
        return true;
    }

    private bool TryModeItem(ItemType type, float now, float chance)
    {
        if (now < nextModeItem) return false;
        var item = Player.Items.FirstOrDefault(i => i.Type == type);
        if (item?.Base is not NativeUsable usable || usable.RemainingCooldown > 0 || !usable.CanStartUsing ||
            Player.CurrentItem != item && random.NextDouble() >= chance)
        {
            nextModeItem = now + profile.Range(2f, 5f);
            return false;
        }
        if (!Equip(item, now)) return Player.CurrentItem == item;
        ushort serial = item.Serial;
        UsableItemsController.ServerEmulateMessage(serial, StatusMessage.StatusType.Start);
        if (UsableItemsController.GetHandler(Player.ReferenceHub).CurrentUsable.ItemSerial != serial)
        {
            nextModeItem = now + 2f;
            return false;
        }
        modeItemUntil = now + usable.UseTime + .2f;
        nextModeItem = modeItemUntil + 3f;
        return true;
    }

    private void ListenForCarrier(float now)
    {
        nextMusicCue = now + profile.Range(.8f, 1.6f);
        float range = AudibleRange(ParavozPresentationPolicy.MusicRange);
        float nearest = range * range;
        Vector3? cue = null;
        foreach (var other in Service.Scene)
        {
            if (!other.IsAlive || !RoundParticipants.IsCarrier(other) || RoundParticipants.IsCarrierIsolated(other)) continue;
            float distance = (other.Position - Player.Position).sqrMagnitude;
            if (distance >= nearest) continue;
            nearest = distance;
            cue = other.Position;
        }
        if (cue is not { } point) return;
        float distanceRatio = Mathf.Sqrt(nearest) / range;
        if (random.NextDouble() < distanceRatio * distanceRatio) return;
        float error = 9f * distanceRatio;
        HearAt(point + new Vector3(profile.Range(-error, error), 0, profile.Range(-error, error)), "music");
    }
}

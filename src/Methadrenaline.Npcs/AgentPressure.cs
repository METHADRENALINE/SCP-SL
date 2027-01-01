using InventorySystem.Items.Usables;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using UnityEngine;
using NativeUsable = InventorySystem.Items.Usables.UsableItem;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private PursuitMemory pursuit;
    private Vector3 chaseBearing;
    private float checkBehindAt;
    private bool shyPursuer;

    private void NoticePursuit(float now, Vector3 bearing, bool shy)
    {
        if (RoundParticipants.Mode is not ("plain" or "blackout" or "escort")) return;
        pursuit.Contact(now, profile.Intelligence, profile.SelfPreservation);
        shyPursuer = shy;
        chaseBearing = bearing;
        if (healUntil <= now && recoveryItem == 0) return;
        if (Player.CurrentItem is { Base: NativeUsable { IsUsing: true } } item && item.Serial == recoveryItem)
        {
            UsableItemsController.ServerEmulateMessage(item.Serial, StatusMessage.StatusType.Cancel);
            Journal?.Emit("npc.interrupt_treatment", new { item.Serial });
        }
        if (recoveryItem != 0)
        {
            if (preparing == recoveryItem) preparing = 0;
            recoveryItem = 0;
            healUntil = 0;
        }
    }

    private void CheckBehind(float now)
    {
        if (now < checkBehindAt || Cries.Careful && shyPursuer || !ClearLine(Player.Camera.position, chaseBearing)) return;
        RememberShot(chaseBearing, chaseBearing);
        alertUntil = Mathf.Max(alertUntil, now + profile.Range(.71f, 1.07f));
        checkBehindAt = now + profile.Range(1.25f, 2.05f) - .38f * profile.Intelligence;
    }

    private bool KeepRunning(float now)
    {
        if (!pursuit.Active(now) || visibleEnemy != null || Player.IsDisarmed || !Player.IsHuman ||
            area == null || evacuating || ridingLift || crossing || approachLocked || grenadePrimed ||
            defensiveItem != 0 || shelterDoor != null || hitReaction.Active(now)) return false;
        if (Player.CurrentItem is not FirearmItem && FindGun() is { } gun) Equip(gun, now);
        CheckBehind(now);
        Flee(chaseBearing, now, now < alertUntil && (!shyPursuer || !Cries.Careful) ? shotBearing : null);
        return true;
    }
}

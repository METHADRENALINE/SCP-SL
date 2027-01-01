using System;
using System.Linq;
using HarmonyLib;
using Interactables;
using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using MapGeneration;
using Methadrenaline.Server;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private static readonly AccessTools.FieldRef<AlphaWarheadActivationPanel, byte> WarheadCardReader =
        AccessTools.FieldRefAccess<AlphaWarheadActivationPanel, byte>("_keycardColliderId");
    private static readonly AccessTools.FieldRef<AlphaWarheadActivationPanel, byte> WarheadStartButton =
        AccessTools.FieldRefAccess<AlphaWarheadActivationPanel, byte>("_activatorColliderId");
    private float nextObjectiveUse;
    private float panelRetryAt, retryControlStand;
    private bool sawLever, sawPanel, returnToPanel, lastLeverArmed, sawPanelUnlocked;
    private float shutdownUntil, leavePanelUntil, watchPanelExitUntil;
    private WarheadDecision warheadDecision;
    private AgentFacilityDecision.Attempts generatorAttempts, panelAttempts;
    private Generator? workingGenerator, coverGenerator;
    private float workUntil;
    private float coverGeneratorUntil;
    private InteractableCollider? plannedControl;
    private Vector3? controlStand;

    private bool TryGenerator(float now)
    {
        if (area?.Room.Zone != FacilityZone.HeavyContainment || Player.IsDisarmed || visibleEnemy != null ||
            Player.IsHuman && (now < threatenUntil || now < forgetAt)) return false;
        bool defend = Player.IsSCP;
        if (coverGenerator is { } recent)
        {
            if (now < coverGeneratorUntil && !defend && recent.Base && now >= alertUntil &&
                InteractableCollider.TryGetCollider(recent.Base, 0, out var lid) && CanSeeControl(ControlCenter(lid)) &&
                CanReach(lid) && recent.IsOpen && recent.Activating)
            {
                Set(Intent.Objective, null, aim: ControlAim(lid));
                if (now < nextObjectiveUse || !FacingControl(lid) || !PressControl(lid)) return true;
                Journal?.Emit("npc.generator", new { defend, button = 0, recent.IsOpen, recent.Activating }, lookGoal);
                Service.RecordInteraction();
                nextObjectiveUse = now + .5f;
            }
            coverGenerator = null;
        }
        Generator? best = null;
        float distance = float.PositiveInfinity;
        if (Generator.TryGetFromRoom(Room.Get(area.Room), out var localGenerators))
        {
            foreach (var candidate in localGenerators)
            {
                if (!candidate.Base || !InteractableCollider.TryGetCollider(candidate.Base,
                    AgentFacilityDecision.GeneratorControl(candidate.IsOpen, defend), out var part)) continue;
                var location = ControlCenter(part);
                bool visible = CanSeeControl(location);
                if (!visible && (defend || !seenGenerators.Contains(candidate))) continue;
                if (visible && (candidate.Engaged || candidate.Activating != defend))
                {
                    seenGenerators.Remove(candidate);
                    continue;
                }
                if (!defend) seenGenerators.Add(candidate);
                float gap = (location - Player.Position).sqrMagnitude;
                if (candidate == workingGenerator && now < workUntil) { best = candidate; break; }
                if (gap < distance) (best, distance) = (candidate, gap);
            }
        }
        if (!defend && best != null) knownGenerators.Add(area);
        else knownGenerators.Remove(area);
        if (!defend && !sawComputer) return false;
        if (!defend && TryBreakRecontainmentGlass(now)) return true;
        if (best == null || RecentlyFailed(best.Base.transform.position, now)) return false;
        byte id = AgentFacilityDecision.GeneratorControl(best.IsOpen, defend);
        if (!InteractableCollider.TryGetCollider(best.Base, id, out var control)) return false;
        int state = best.IsUnlocked ? id + 1 : 0;
        if (!generatorAttempts.CanTry(control, state, now)) return false;
        var permissions = new DoorPermissionsPolicy(best.RequiredPermissions, false, false);
        var card = !defend && !best.IsUnlocked ? CardFor(permissions, best.Base) : null;
        if (!defend && !best.IsUnlocked && card == null && !RoundParticipants.HasLockPicker(Player)) return false;
        if (!CanReach(control))
        {
            if (FindControlStand(control, now) is not { } stand) return false;
            if ((Player.Position - stand).sqrMagnitude < 3f) generatorAttempts.Failed(control, state, now);
            Set(Intent.Objective, stand, aim: ControlAim(control));
            return true;
        }
        Set(Intent.Objective, null, quiet: true, aim: ControlAim(control));
        if (now >= nextObjectiveUse && FacingControl(control) && (card == null || Equip(card, now)))
        {
            if (best.Engaged || best.Activating != defend || !PressControl(control)) return true;
            Journal?.Emit("npc.generator", new { defend, button = id, best.IsUnlocked, best.IsOpen, best.Activating, best.Engaged }, lookGoal);
            if (!best.Engaged && best.Activating == defend && best.IsUnlocked == (state != 0) && best.IsOpen == (id != 0))
                generatorAttempts.Failed(control, state, now);
            else
            {
                generatorAttempts = default;
                workingGenerator = id == 0 ? best : null;
                workUntil = now + 4f;
            }
            nextObjectiveUse = now + profile.Range(.5f, .74f);
            if (!defend && id == 1 && best.Activating)
            {
                readyWeaponAt = now + profile.Range(.25f, .65f);
                if (random.NextDouble() < .15f + .39f * profile.Intelligence)
                {
                    coverGenerator = best;
                    coverGeneratorUntil = now + 1.5f;
                }
            }
            Service.RecordInteraction();
        }
        return true;
    }

    private bool TryBreakRecontainmentGlass(float now)
    {
        if (area?.RecontainmentGlass is not { IsBroken: false } glass || FindGun(ordinaryOnly: true) == null) return false;
        var eye = Player.Camera;
        Vector3 point = glass.CenterOfMass;
        Vector3 delta = point - eye.position;
        if (delta.sqrMagnitude > 22f * 22f || !InView(delta) || !Physics.Raycast(eye.position, delta.normalized, out var hit,
            delta.magnitude + .5f, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) ||
            hit.collider.GetComponentInParent<BreakableWindow>() != glass) return false;
        Set(Intent.Objective, null, aim: point - delta.normalized * .3f);
        if (Vector3.Dot(eye.forward, delta.normalized) > .997f) FireGun(now, delta.magnitude, null);
        return true;
    }

    private void ResetWarhead()
    {
        sawLever = sawPanel = returnToPanel = lastLeverArmed = sawPanelUnlocked = false;
        panelRetryAt = shutdownUntil = leavePanelUntil = watchPanelExitUntil = 0;
        panelAttempts = default;
        warheadDecision = default;
    }

    private bool TryWarhead(float now)
    {
        if (!WarheadWarning) shutdownUntil = 0;
        if (!willArmWarhead || area == null || RoundParticipants.Mode is "paravoz" or "hideandseek" ||
            !Player.IsHuman || Player.IsDisarmed || visibleEnemy != null || now < threatenUntil ||
            WarheadWarning || AlphaWarheadController.Detonated ||
            AlphaWarheadNukesitePanel.Singleton is not { } lever ||
            AlphaWarheadActivationPanel.Instance is not { } panel) return false;

        bool atSurface = area.Room.Zone == FacilityZone.Surface;
        KeycardItem? card = null;
        if (atSurface)
        {
            bool inSight = InteractableCollider.TryGetCollider(panel, WarheadCardReader(panel), out var reader) && CanSeeControl(ControlCenter(reader)) ||
                InteractableCollider.TryGetCollider(panel, WarheadStartButton(panel), out var button) && CanSeeControl(ControlCenter(button));
            if (inSight)
            {
                bool unlocked = AlphaWarheadActivationPanel.IsUnlocked;
                if (!sawPanel || sawPanelUnlocked != unlocked)
                {
                    panelRetryAt = 0;
                    warheadDecision.ResetProgress();
                }
                sawPanel = true;
                sawPanelUnlocked = unlocked;
            }
            if (now < panelRetryAt) return false;
            if (!sawPanelUnlocked) card = CardFor(panel.PermissionsPolicy, panel);
            if (sawPanel && !sawPanelUnlocked && card == null)
            {
                returnToPanel = false;
                return false;
            }
            if (!returnToPanel)
            {
                float distance = SurfaceDistance(area.Room.transform, Player.Position, WarheadEntrance());
                if (!warheadDecision.CheckPanel(card != null, sawPanel && !sawPanelUnlocked, sawPanelUnlocked,
                    distance, profile.Curiosity, profile.Boldness, Player.Health / Player.MaxHealth, random)) return false;
                returnToPanel = true;
                warheadDecision.ResetProgress();
                Journal?.Emit("npc.warhead.inspect", new { hasCard = card != null, sawPanel, sawPanelUnlocked }, Player.Position);
            }
            if (!sawPanel) return ApproachWarheadPanel(now);
            if (inSight && card != null) Equip(card, now);
        }
        else if (area.Room.Name == RoomName.HczWarhead && InteractableCollider.TryGetCollider(lever, 2, out var switchControl) &&
            CanSeeControl(ControlCenter(switchControl)))
        {
            if (!sawLever || lastLeverArmed != lever.Networkenabled) warheadDecision.ResetProgress();
            sawLever = true;
            lastLeverArmed = lever.Networkenabled;
            returnToPanel = lastLeverArmed && now >= panelRetryAt;
        }

        if (now < panelRetryAt) return false;
        if (returnToPanel && !atSurface)
        {
            if (area.Exits.Count > 0 && area.Exits.TrueForAll(e => e.Lift != null))
            {
                FacilityMap.Passage? exit = null;
                float best = float.PositiveInfinity;
                foreach (var edge in area.Exits)
                {
                    if (edge.Lift == null || !KnowsEntrance(edge) || float.IsPositiveInfinity(Passable(edge))) continue;
                    float cost = (edge.Entrance - Player.Position).sqrMagnitude;
                    if (edge == passage) { exit = edge; break; }
                    if (cost < best) { exit = edge; best = cost; }
                }
                return exit != null && FollowPassage(exit, now, Intent.Objective, true);
            }
            var nextZone = area.Room.Zone switch
            {
                FacilityZone.LightContainment => FacilityZone.HeavyContainment,
                FacilityZone.HeavyContainment => FacilityZone.Entrance,
                _ => FacilityZone.Surface
            };
            if (nextZone == FacilityZone.Surface && TryFindGateLift(now, Intent.Objective)) return true;
            return Advance(now, nextZone, Intent.Objective, true);
        }
        if (!atSurface)
        {
            if (LocalTrail() != RoomTrails.Silo || lastLeverArmed) return false;
            if (!sawLever) return TryScoutRoom(RoomTrails.Silo, now);
        }
        IInteractable target = atSurface ? panel : lever;
        byte id = atSurface ? sawPanelUnlocked ? WarheadStartButton(panel) : WarheadCardReader(panel) : (byte)2;
        if (!InteractableCollider.TryGetCollider(target, id, out var control)) return PauseWarheadSearch(now);
        if (!panelAttempts.CanTry(control, id, now) ||
            !warheadDecision.MakingProgress(Vector3.Distance(Player.Position, ControlCenter(control)), now))
            return PauseWarheadSearch(now);
        bool reachable = CanReach(control);
        var controlRoom = Service.Map.At(ControlCenter(control));
        if (!reachable && (controlRoom == null || controlRoom != area &&
            Service.Map.Route(area, controlRoom, RememberedCost) == null)) return PauseWarheadSearch(now);
        if (!reachable)
        {
            if (FindControlStand(control, now) is not { } stand) return PauseWarheadSearch(now);
            if (Service.Map.At(stand + Vector3.up) is { } destination && destination != area &&
                Service.Map.Route(area, destination, RememberedCost) == null) return PauseWarheadSearch(now);
            Set(Intent.Objective, stand, aim: ControlAim(control));
            return true;
        }
        Set(Intent.Objective, null, quiet: true, aim: ControlAim(control));
        if (now < nextObjectiveUse || !FacingControl(control)) return true;
        if (!Service.TryClaimWarhead(this, now)) return PauseWarheadSearch(now);
        if (card != null && !Equip(card, now)) return true;
        if (atSurface)
        {
            if (!PressControl(control)) return true;
            if (sawPanelUnlocked)
            {
                returnToPanel = false;
                if (AlphaWarheadController.InProgress)
                {
                    knowsCountdown = true;
                    leavePanelUntil = now + profile.Range(4f, 6f);
                    watchPanelExitUntil = random.NextDouble() < .18f + .46f * profile.SelfPreservation
                        ? now + profile.Range(.55f, 1.4f) : 0;
                    warheadDecision.ResetProgress();
                }
                else PauseWarheadSearch(now);
            }
            else
            {
                sawPanelUnlocked = AlphaWarheadActivationPanel.IsUnlocked;
                if (!sawPanelUnlocked) panelAttempts.Failed(control, id, now);
                else warheadDecision.ResetProgress();
            }
        }
        else
        {
            if (!lever.Networkenabled && !PressControl(control)) return true;
            returnToPanel = lastLeverArmed = lever.Networkenabled;
            if (!lastLeverArmed) panelAttempts.Failed(control, id, now);
            else warheadDecision.ResetProgress();
        }
        Journal?.Emit("npc.warhead", new { atSurface, button = id, lastLeverArmed, sawPanelUnlocked, knowsCountdown }, lookGoal);
        nextObjectiveUse = now + .95f;
        Service.RecordInteraction();
        return true;
    }

    private bool PauseWarheadSearch(float now)
    {
        panelRetryAt = now + profile.Range(18f, 28f);
        warheadDecision.ResetProgress();
        returnToPanel = false;
        return false;
    }

    private bool TryEmergencyShutdown(float now)
    {
        if (area?.Room.Name != RoomName.HczWarhead || !Player.IsHuman || Player.IsDisarmed ||
            visibleEnemy != null || returnToPanel || now < threatenUntil ||
            AlphaWarheadNukesitePanel.Singleton is not { } panel ||
            !InteractableCollider.TryGetCollider(panel, 1, out var cancel) || !CanSeeControl(ControlCenter(cancel))) return false;
        if (shutdownUntil == 0)
        {
            float chance = .1f + .44f * profile.SelfPreservation + .33f * profile.Intelligence;
            shutdownUntil = random.NextDouble() < chance ? now + profile.Range(4f, 7f) : -1f;
        }
        if (now >= shutdownUntil) return false;
        if (!CanReach(cancel))
        {
            if (FindControlStand(cancel, now) is not { } stand) return false;
            Set(Intent.Objective, stand, true, aim: ControlAim(cancel));
            return true;
        }
        Set(Intent.Objective, null, aim: ControlAim(cancel));
        if (!FacingControl(cancel) || now < nextObjectiveUse || !PressControl(cancel)) return true;
        shutdownUntil = -1;
        Journal?.Emit("npc.warhead", new { cancel = true, active = AlphaWarheadController.InProgress }, lookGoal);
        Service.RecordInteraction();
        return true;
    }

    private Vector3 ControlAim(InteractableCollider control)
    {
        Vector3 eye = Player.Camera.position;
        Vector3 delta = ControlCenter(control) - eye;
        return eye + delta.normalized * Mathf.Max(.2f, delta.magnitude - .3f);
    }

    private bool FacingControl(InteractableCollider control) =>
        Vector3.Dot(Player.Camera.forward, (ControlCenter(control) - Player.Camera.position).normalized) > .94f;

    private bool CanSeeControl(Vector3 position)
    {
        Vector3 delta = position - Player.Camera.position;
        return delta.sqrMagnitude < 25f * 25f && InView(delta) &&
            ClearLine(Player.Camera.position, position - delta.normalized * Mathf.Min(.3f, delta.magnitude * .5f));
    }

    private Vector3? FindControlStand(InteractableCollider control, float now)
    {
        if (control == plannedControl)
        {
            if (controlStand is { } saved && !RecentlyFailed(saved, now) &&
                Flat(saved - Player.Position).sqrMagnitude > .24f) return saved;
            if (controlStand == null && now < retryControlStand) return null;
        }
        retryControlStand = now + .7f;
        plannedControl = control;
        controlStand = null;
        Vector3 panel = ControlCenter(control);
        float score = float.PositiveInfinity;
        for (int i = 0; i < 16; i++)
        {
            float angle = Mathf.PI * .25f * (i % 8);
            Vector3 offset = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * (i < 8 ? 1.15f : 1.8f);
            if (!FacilityMap.StandingFloor(panel + offset, out var floor) || RecentlyFailed(floor, now)) continue;
            if (floor.y > panel.y - .28f || panel.y - floor.y > 2.65f ||
                Flat(floor - Player.Position).sqrMagnitude <= .24f) continue;
            var standArea = Service.Map.At(floor + Vector3.up);
            if (standArea == null || area != null && standArea != area && Service.Map.At(panel) == area) continue;
            Vector3 eye = floor + Vector3.up * 1.55f;
            Vector3 line = panel - eye;
            if (line.sqrMagnitude > 7.4f) continue;
            float candidate = Vector3.Distance(floor, Player.Position);
            if (Service.Map.MeshCount > 0 && !FloorMesh(floor + Vector3.up, out _)) candidate += 60f;
            if (candidate >= score || !ClearLine(eye, panel - line.normalized * .24f)) continue;
            (controlStand, score) = (floor, candidate);
        }
        return controlStand;
    }
}

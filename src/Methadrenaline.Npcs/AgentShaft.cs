using System.Collections.Generic;
using Interactables.Interobjects;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly struct Shaft
    {
        internal readonly Vector3 Center;
        internal readonly Vector3 Outward;
        private readonly Vector3 side;
        private readonly float extent;

        internal Shaft(ElevatorDoor door)
        {
            Center = door.TargetPosition;
            var entrance = Flat(door.transform.position - Center);
            Outward = entrance.normalized;
            side = Vector3.Cross(Vector3.up, Outward);
            extent = entrance.magnitude + .14f;
        }

        internal bool Contains(Vector3 point)
        {
            var delta = point - Center;
            return ShaftSafety.AtLanding(delta.y) &&
                ShaftSafety.Contains(Vector3.Dot(delta, side), Vector3.Dot(delta, Outward), extent);
        }

        internal bool Clip(Vector3 position, ref Vector3 step)
        {
            var delta = position - Center;
            if (!ShaftSafety.AtLanding(delta.y)) return false;
            float dx = Vector3.Dot(step, side), dz = Vector3.Dot(step, Outward);
            if (!ShaftSafety.Clip(Vector3.Dot(delta, side), Vector3.Dot(delta, Outward), extent, ref dx, ref dz)) return false;
            step = side * dx + Outward * dz + Vector3.up * step.y;
            return true;
        }
    }

    private readonly List<Shaft> nearbyShafts = new(2);
    private FacilityMap.Passage? checkingShaft;
    private float shaftLookUntil, nextShaftLook, retryShaftExit;

    private void ResetShaftGuard()
    {
        nearbyShafts.Clear();
        checkingShaft = null;
        shaftLookUntil = nextShaftLook = retryShaftExit = 0f;
    }

    internal static bool InOpenShaft(FacilityMap.Area room, Vector3 point)
    {
        foreach (var edge in room.Exits)
            if (edge.OpenShaft && edge.Door is ElevatorDoor door && new Shaft(door).Contains(point))
                return true;
        return false;
    }

    private void GuardShaft(float now, ref Vector3 look, bool freeLook)
    {
        nearbyShafts.Clear();
        if (area == null || ObservedStatue || Motor == null) return;
        var position = Player.Position;
        var jump = Motor.JumpController;
        foreach (var edge in area.Exits)
        {
            if (!edge.OpenShaft || edge.Door is not ElevatorDoor door || edge.Lift is not { } lift) continue;
            var shaft = new Shaft(door);
            var gap = position - shaft.Center;
            if (!ShaftSafety.AtLanding(gap.y) || gap.sqrMagnitude > 64f) continue;
            if ((lift.transform.position - shaft.Center).sqrMagnitude < .04f &&
                (lift.IsReadyForUserInput || lift.WorldspaceBounds.Contains(position))) continue;
            nearbyShafts.Add(shaft);
            if (shaft.Contains(position))
            {
                Input = Flat(edge.Across(-1.1f) - position).normalized;
                if (freeLook) look = Input;
                if (jump != null && Motor.MainModule.IsGrounded && now >= retryShaftExit &&
                    gap.y < Motor.MainModule.CharController.height * .5f - .15f)
                {
                    jump.WantsToJump = true;
                    retryShaftExit = now + .65f;
                    Journal?.Emit("npc.lift", new { action = "exit_shaft", from = edge.From.Index }, position);
                }
                freeLook = false;
            }
            var point = shaft.Center + Vector3.up;
            if (!freeLook || evacuating || !CanInspect(point, 6f)) continue;
            if (now >= nextShaftLook)
            {
                nextShaftLook = now + profile.Range(3.5f, 6.5f);
                if (ShaftSafety.Glance(profile.Curiosity, (float)random.NextDouble()))
                {
                    checkingShaft = edge;
                    shaftLookUntil = now + profile.Range(.4f, .68f);
                }
            }
            if (checkingShaft == edge && now < shaftLookUntil)
            {
                bool below = edge.Destination != null && edge.Destination.TargetPosition.y > shaft.Center.y;
                look = point - Player.Camera.position + Vector3.up * (below ? 3f : -2f);
            }
        }
        if (nearbyShafts.Count == 0) return;
        var stride = Input * .32f;
        foreach (var shaft in nearbyShafts)
        {
            if (jump != null && jump.WantsToJump && !shaft.Contains(position))
            {
                var leap = Input.normalized * 4f;
                if (shaft.Clip(position, ref leap)) jump.WantsToJump = false;
            }
            if (!shaft.Clip(position, ref stride)) continue;
            Input = stride / .32f;
            if (passage == null && Goal is { } goal && shaft.Contains(goal) && Intent is Intent.Search or Intent.Explore)
            {
                ForgetGoal(goal, now, "open_shaft");
                NextDecision = now;
            }
        }
    }

    internal void GuardShaftStep(Vector3 position, ref Vector3 step)
    {
        foreach (var shaft in nearbyShafts) shaft.Clip(position, ref step);
    }
}

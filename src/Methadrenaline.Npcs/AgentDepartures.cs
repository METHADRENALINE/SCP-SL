using System.Collections.Generic;
using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly DepartureMemory<Player> departures = new();
    private readonly List<(Player Person, Vector3 Point, FacilityMap.Passage? Gate, float Motion)> travellers = new();

    private void ForgetDeparture(Player subject) => departures.Forget(subject);

    private void ClearDepartures()
    {
        departures.Clear();
        travellers.Clear();
    }

    private void ObserveDepartures(float now)
    {
        if (area == null || ridingLift || nearbyAllies.Count > 8 || profile.Intelligence < .55f) return;
        travellers.Clear();
        foreach (var other in nearbyAllies)
        {
            if (other.RoleBase is not IFpcRole role || JudgedHostile(other)) continue;
            var point = other.Position;
            FacilityMap.Passage? gate = null;
            float motion = 0f;
            foreach (var edge in area.Exits)
            {
                if (edge.Lift != null || !KnowsEntrance(edge)) continue;
                var offset = point - edge.Entrance;
                if (Mathf.Abs(offset.y) > 2.5f || Flat(offset).sqrMagnitude > 12.25f ||
                    edge.Door != null && !DoorIsBroken(edge.Door) && edge.Door.GetExactState() < .78f) continue;
                var normal = edge.Across(1f) - edge.Entrance;
                if (Mathf.Abs(Vector3.Dot(offset, Vector3.Cross(Vector3.up, normal))) > 1.65f) continue;
                motion = Vector3.Dot(role.FpcModule.Motor.Velocity, normal);
                gate = edge;
                break;
            }
            travellers.Add((other, point, gate, motion));
        }

        foreach (var subject in travellers)
        {
            int nearby = 0;
            Player? partner = null;
            foreach (var other in travellers)
            {
                if (other.Person == subject.Person || (subject.Point - other.Point).sqrMagnitude > 16f) continue;
                nearby++;
                if (other.Gate == subject.Gate && other.Motion > .9f) partner = other.Person;
            }
            if (subject.Gate != null && subject.Motion > .9f && nearby == 1 && partner != null)
                departures.Depart(subject.Person, partner, subject.Gate, now);
            else if (departures.Observe(subject.Person, subject.Motion < -.9f ? subject.Gate : null, nearby == 0, now) &&
                random.NextDouble() < .5f * profile.Intelligence + .35f * profile.Curiosity + .15f * profile.SelfPreservation)
                SuspectReturn(subject.Person, now);
        }
    }
}

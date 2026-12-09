using Interactables.Interobjects;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private ElevatorChamber? berthCabin;
    private readonly float[] berthClearance = new float[9];
    private Vector3 localBerth;
    private float nextBerth;

    internal bool AboardForDeparture(ElevatorChamber cabin) =>
        ridingLift && passage?.Lift == cabin && passage.Destination != cabin.DestinationDoor &&
        cabin.WorldspaceBounds.Contains(Player.Position);

    private bool HasBoardingSpace(ElevatorChamber cabin)
    {
        var bounds = cabin.WorldspaceBounds;
        var width = bounds.Bounds.size;
        int capacity = Mathf.Clamp(Mathf.FloorToInt(width.x / .85f), 1, 3) *
            Mathf.Clamp(Mathf.FloorToInt(width.z / .85f), 1, 3);
        foreach (var other in Service.Scene)
        {
            if (other == Player || !other.IsAlive) continue;
            if (bounds.Contains(other.Position) ||
                Service.Find(other.ReferenceHub) is { } actor && actor.InLiftDoorway(cabin))
                if (--capacity == 0) return false;
        }
        return true;
    }

    private Vector3 Berth(ElevatorChamber cabin, float now)
    {
        var bounds = cabin.WorldspaceBounds;
        if (berthCabin != cabin || now >= nextBerth)
        {
            var extents = bounds.Bounds.extents;
            float width = Mathf.Max(0, extents.x - .55f), depth = Mathf.Max(0, extents.z - .55f);
            for (int i = 0; i < berthClearance.Length; i++) berthClearance[i] = 3f;
            foreach (var other in Service.Scene)
            {
                if (other == Player || !other.IsAlive) continue;
                var pos = other.Position;
                if (bounds.Contains(pos)) AccountFor(bounds.WorldToLocal(pos));
                if (Service.Find(other.ReferenceHub) is { } actor && actor.berthCabin == cabin && now < actor.nextBerth)
                    AccountFor(actor.localBerth);
            }
            float best = float.NegativeInfinity;
            int offset = Player.PlayerId % berthClearance.Length;
            Vector3 previous = localBerth;
            for (int i = 0; i < berthClearance.Length; i++)
            {
                int cell = (i + offset) % berthClearance.Length;
                var candidate = Seat(cell);
                float score = berthClearance[cell] + (berthCabin == cabin && previous == candidate ? .35f : 0f);
                if (score <= best) continue;
                best = score;
                localBerth = candidate;
            }
            Vector3 Seat(int i) => new((i % 3 - 1) * width, 0, (i / 3 - 1) * depth);
            void AccountFor(Vector3 occupant)
            {
                occupant.y = 0;
                for (int i = 0; i < berthClearance.Length; i++)
                    berthClearance[i] = Mathf.Min(berthClearance[i], (Seat(i) - occupant).sqrMagnitude);
            }
            nextBerth = now + profile.Range(1.3f, 2.2f);
            berthCabin = cabin;
        }
        var result = bounds.LocalToWorld(localBerth);
        result.y = Player.Position.y;
        return result;
    }

    private void SteerToBerth(ElevatorChamber cabin, float now)
    {
        steeringGoal = Berth(cabin, now);
        steeringOrigin = Player.Position;
        walking = Flat(steeringGoal - steeringOrigin).sqrMagnitude > .1f;
    }

    private void ObserveCabin(float now)
    {
        Observe(now);
        if (visibleEnemy == null) TryReprisal(now, keepRoute: true);
    }

    private void StepInCabin(ElevatorChamber cabin, float now)
    {
        var position = Player.Position;
        Vector3 target = Berth(cabin, now);
        Vector3 look = Vector3.zero;
        if (visibleEnemy is { IsAlive: true } enemy)
        {
            var point = AimPoint(enemy);
            if (ClearLine(Player.Camera.position, point))
            {
                look = point - Player.Camera.position;
                var away = Flat(position - enemy.Position).normalized;
                var side = Vector3.Cross(Vector3.up, away);
                float drift = Mathf.Sin(now * 2.4f + noisePhase);
                var bounds = cabin.WorldspaceBounds;
                var local = bounds.WorldToLocal(target + away * .55f + side * drift * .9f);
                var size = bounds.Bounds.extents;
                float x = Mathf.Max(0, size.x - .45f), z = Mathf.Max(0, size.z - .45f);
                target = bounds.LocalToWorld(new Vector3(Mathf.Clamp(local.x, -x, x), local.y, Mathf.Clamp(local.z, -z, z)));
                Attack(now);
            }
        }
        var delta = Flat(target - position);
        Input = delta.sqrMagnitude > .012f ? Vector3.ClampMagnitude(delta * 2f, 1f) : Vector3.zero;
        if (look == Vector3.zero) look = now < alertUntil ? shotBearing - Player.Camera.position : Input;
        if (look.sqrMagnitude < .01f) return;
        float turn = profile.TurnSpeed * Time.fixedDeltaTime;
        Yaw = Mathf.MoveTowardsAngle(Yaw, Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg, turn);
        Pitch = Mathf.MoveTowards(Pitch, Mathf.Atan2(look.y, Flat(look).magnitude) * Mathf.Rad2Deg, turn);
    }
}

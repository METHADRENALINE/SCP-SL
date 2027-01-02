using System;

namespace Methadrenaline.Npcs;

internal readonly struct JumpArc
{
    private readonly float speed, impulse, gravity, step;
    internal JumpArc(float speed, float impulse, float gravity, float step)
    {
        this.speed = speed;
        this.impulse = impulse;
        this.gravity = gravity;
        this.step = step;
    }

    internal float Apex => gravity > 0f ? impulse * impulse / (2f * gravity) : 0f;

    internal float Height(float time) => time * (impulse - .5f * gravity * time);

    internal float Travel(float time) => time * speed;

    internal bool CanUsePlatformRoute()
    {
        const float ledge = .072f, rail = .89f, deck = 1.454f, skin = .06f;
        return Reach(deck - ledge, 1.9f, out _) ||
            Reach(rail - ledge - skin, .52f, out _) && Reach(deck - rail, 1.37f, out _);
    }

    internal bool Reach(float rise, float distance, out float flight)
    {
        flight = 0f;
        if (speed <= 0f || impulse <= 0f || gravity <= 0f || distance <= 0f || rise < -.65f ||
            rise > Apex + step) return false;
        float fall = (float)Math.Sqrt(Math.Max(0f, impulse * impulse - 2f * gravity * rise));
        flight = (impulse + fall) / gravity;
        return flight < 1.4f && distance <= Travel(flight);
    }

    internal bool ClearRail(float drop, float railDrop, float clearance, float distance, float dt, out float flight)
    {
        flight = 0f;
        if (speed <= 0f || impulse <= 0f || gravity <= 0f || drop <= railDrop || drop > 1.7f ||
            railDrop <= 0f || clearance <= 0f || distance <= clearance || dt <= 0f) return false;
        float atRail = (impulse + (float)Math.Sqrt(impulse * impulse + 2f * gravity * railDrop)) / gravity;
        flight = (impulse + (float)Math.Sqrt(impulse * impulse + 2f * gravity * drop)) / gravity;
        return flight < 1.4f && Travel(atRail - dt) >= clearance && Travel(flight - dt) >= distance;
    }

    internal static bool CanCrouch(float speed, float ratio) => speed > 0f && ratio is > 0f and < 1f;

    internal static float FootOffset(float height, float radius, float centerY) =>
        Math.Max(height * .5f, radius) - centerY;

    internal static bool Embedded(float depth, float skin, float halfHeight) =>
        depth > skin + .055f && depth < Math.Min(.55f, halfHeight - .05f);

    internal static bool AtLanding(float distance, float speed, float deltaTime) =>
        distance <= Math.Max(.025f, speed * deltaTime * .52f);
}

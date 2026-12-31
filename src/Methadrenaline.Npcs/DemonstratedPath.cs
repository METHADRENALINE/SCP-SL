using MapGeneration;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed class DemonstratedPath(RoomName room, Vector3[] spine, int jumpFrom = -1,
    bool oneWay = false, bool glass = false, int reverseJumpFrom = -1, int secondJump = -1, int thirdJump = -1, int reverseSecondJump = -1)
{
    internal readonly RoomName Room = room;
    internal readonly Vector3[] Spine = spine;
    internal readonly int JumpFrom = jumpFrom, ReverseJumpFrom = reverseJumpFrom;
    internal readonly bool OneWay = oneWay, Glass = glass;
    internal bool JumpAt(int node, int direction) => direction > 0
        ? node == JumpFrom || node == secondJump || node == thirdJump : node == ReverseJumpFrom || node == reverseSecondJump;

    internal static readonly DemonstratedPath SurfaceStairs = new(RoomName.Outside,
        [new(2.7f,.95f,-2.3f), new(2.7f,.95f,-10.6f), new(2.8f,.95f,-13.7f), new(5.6f,0,-13.9f),
            new(8.8f,-2f,-13.9f), new(10.6f,-2.5f,-13.9f), new(10.9f,-2.5f,-17.5f), new(10.9f,-2.5f,-31.5f),
            new(11.5f,-2.5f,-34.6f), new(15.2f,-4.5f,-35.2f), new(19.2f,-7f,-35.4f), new(22.5f,-8.1f,-36f)]);

    internal static readonly DemonstratedPath SurfaceRamp = new(RoomName.Outside,
        [new(96.4f,-6.4f,-39.4f), new(101.7f,-5.5f,-39.1f), new(104.3f,-5,-38.9f),
            new(105.4f,-4.3f,-36.4f), new(101.3f,-4.3f,-36.3f), new(94,-4.3f,-36.3f), new(87.2f,-4.3f,-36.4f)],
            jumpFrom: 2);

    internal static readonly DemonstratedPath GateBDrop = new(RoomName.Outside,
        [new(63.7f,-4.31f,-32f), new(63.3f,-4.31f,-33.95f), new(60.56f,-4.31f,-35.48f),
            new(56.05f,-8.35f,-37.65f), new(53.6f,-8.35f,-38.78f)], jumpFrom: 2, oneWay: true);

    internal static readonly DemonstratedPath[] All =
    {
        new(RoomName.EzGateA, [new(-4.15f,5,-10.9f), new(-4.2f,5,-11), new(-2.6f,5,-8.8f),
            new(-4.9f,5,-3.6f), new(-5.1f,5,-1.1f), new(-6.7f,5,1.3f), new(-6.9f,4,3.8f),
            new(-6.7f,3,5.8f), new(-4.5f,3,5.8f), new(-4.5f,2.4f,3.8f), new(-5,1,.9f), new(-4.7f,1,-1.3f),
            new(-1.9f,1,-1.4f), new(0,1,.2f), new(0,1,6.1f)]),
        new(RoomName.EzGateA, [new(-4.15f,5,-10.9f), new(-4.4f,5,-11.6f), new(-2.1f,5,-9.9f),
            new(.1f,5,-7.7f), new(-.7f,1,-3.3f), new(-1.7f,1,-.9f), new(0,1,.9f), new(0,1,6.1f)],
            jumpFrom: 3, oneWay: true, glass: true),
        new(RoomName.EzGateB, [new(1.7f,3.85f,-6.25f), new(2.3f,3.9f,-7.4f), new(2.4f,3.3f,-10.2f),
            new(1.7f,2.2f,-12.4f), new(-.8f,1,-12.3f), new(-2.6f,1,-10.3f), new(-5.2f,1,-9.9f),
            new(-5,1,-4.6f), new(-5.3f,1,3.4f), new(-3.3f,1,5.3f), new(0,1,5.8f)]),
        new(RoomName.EzGateB, [new(1.7f,3.85f,-6.25f), new(2.2f,3.8f,-5.7f), new(.5f,3.9f,-3.7f),
            new(-.4f,4.1f,-1.3f), new(-4.6f,1.1f,1.3f), new(-4.2f,1,4.6f), new(-1.8f,1,6), new(0,1,6.1f)],
            jumpFrom: 3, oneWay: true),
        new(RoomName.Hcz106, [new(21,1,-7), new(20.8f,1,-1.7f), new(18.8f,1,.1f), new(8,1,.2f),
            new(0,1,0), new(-6.7f,1,0)]),
        new(RoomName.Hcz106, [new(21,1,-7), new(21,1,-17.8f), new(20,1,-20.5f), new(17.5f,1,-21.3f),
            new(11.2f,1,-21.2f), new(6.7f,1.8f,-20.7f), new(-3,1.8f,-20.7f),
            new(-5.2f,1.9f,-19.2f), new(-5.1f,1.9f,-11), new(-4.9f,1.8f,-5.7f), new(-6.1f,1,-2.7f), new(-6.7f,1,0)]),
        new(RoomName.Hcz106, [new(3.6f,1,.6f), new(6,1,-.6f), new(7.7f,1.75f,-1.2f), new(9.1f,2.4f,-3),
            new(11.4f,2.4f,-6), new(12,2.4f,-12), new(11.8f,2.4f,-14), new(10.4f,2.4f,-16.2f),
            new(7.7f,2.4f,-17), new(2.2f,2.4f,-16.8f), new(0,2.4f,-15.3f), new(-1,2.4f,-12.7f),
            new(-.9f,2.4f,-7.5f), new(.3f,2.4f,-5.2f), new(.57f,2.4f,-3.23f), new(-1.6f,1.75f,-1.16f),
            new(-3.65f,1,-.55f), new(-5.5f,1,.3f)],
            jumpFrom: 1, reverseJumpFrom: 16, secondJump: 2, thirdJump: 14, reverseSecondJump: 15),
        new(RoomName.Hcz049, [new(-5,90,-10.3f), new(.3f,90,-9.9f), new(2.8f,90,-8.9f), new(3.6f,90,-6.2f),
            new(2.7f,90,-3.6f), new(1,90,-1.4f), new(-2,90,-.5f), new(-10,90,.5f), new(-17,90,.4f),
            new(-18.6f,90,2.5f), new(-20,90,7.2f), new(-19.1f,90,17.3f), new(-18,90,19.8f),
            new(-10,90,20.7f), new(-4.7f,90,20.2f), new(-4.7f,90,18.3f)]),
        new(RoomName.Hcz049, [new(-4.3f,90,-10.4f), new(.9f,90,-9.9f), new(3.4f,90,-8.6f), new(3.9f,90,-6),
            new(5.5f,90,-.8f), new(11,90,-.3f), new(13.4f,91,.2f), new(15.2f,91.7f,2.2f),
            new(15.6f,94,7), new(15.7f,94,13), new(15,92.6f,16.8f), new(13.7f,92.1f,19.1f),
            new(11.2f,91.5f,19.8f), new(6.1f,90,19.8f), new(-2.1f,90,19.5f), new(-4.5f,90,18.3f)]),
        SurfaceStairs,
        GateBDrop,
        SurfaceRamp
    };
}

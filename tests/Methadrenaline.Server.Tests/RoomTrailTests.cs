using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class RoomTrailTests
{
    private static int Nearest(RoomTrail trail, float x, float y, float z) =>
        Enumerable.Range(0, trail.Points.Length).MinBy(i => trail.Points[i].Distance(new(x, y, z)));

    [Fact]
    public void DeniedMicroDoorOnlyBlocksTheUpperRoomForTheObserver()
    {
        var room = RoomTrails.Micro;
        int start = Nearest(room, 6, 1, 0);
        int weapon = Nearest(room, 4, 5.5f, -.6f);
        int downstairs = Nearest(room, 3, 1, -4);
        var denied = new TrailPlan();
        var authorized = new TrailPlan();
        var random = new Random(17);
        denied.AvoidDoor(room, 1.34f, 4.49f, .72f, 1, 0);
        denied.Measure(room, start, true, random);
        authorized.Measure(room, start, false, random);
        Assert.False(denied.To(weapon));
        Assert.True(denied.To(downstairs));
        Assert.True(authorized.To(weapon));
        denied.ClearBarriers();
        denied.Measure(room, start, false, random);
        Assert.True(denied.To(weapon));
    }

    [Fact]
    public void ClosedCandyLabLeavesTheLobbyAndSideRoomAvailable()
    {
        var room = RoomTrails.Candy;
        var plan = new TrailPlan();
        plan.AvoidDoor(room, -2.26f, -.04f, 1.99f, .76604f, .64279f);
        plan.Measure(room, 0, true, new Random(330));
        Assert.False(plan.To(4));
        Assert.True(plan.To(7));
        Assert.True(plan.To(8));
    }

    [Fact]
    public void ABlockedArmoryDoorDoesNotBecomePassableByFollowingTheRecordingBackwards()
    {
        var room = RoomTrails.Armory;
        var plan = new TrailPlan();
        var random = new Random(38);
        plan.AvoidDoor(room, -.25f, -.01f, 0, -1, 0);
        plan.Measure(room, 0, true, random);
        Assert.False(plan.To(1));
        Assert.False(plan.To(3));
        Assert.True(plan.To(4));
        plan.Measure(room, 3, true, random);
        Assert.False(plan.To(0));
    }

    [Fact]
    public void ClosingOneServerRoomDoorLeavesTheOtherApproach()
    {
        var room = RoomTrails.Servers;
        var plan = new TrailPlan();
        var random = new Random(1);
        plan.AvoidDoor(room, 4.89f, -4.5f, 2.25f, 0, 1);
        plan.Measure(room, 8, false, random);
        Assert.True(plan.To(11));
        Assert.Contains(15, Enumerable.Range(0, plan.Count).Select(i => plan[i]));
        plan.AvoidDoor(room, 4.06f, -4.5f, 5.44f, -1, 0);
        plan.Measure(room, 8, false, random);
        Assert.False(plan.To(11));
    }

    [Fact]
    public void WalksHaveLocalReversibleStepsAndNoLiftTeleports()
    {
        RoomTrail[] rooms = [RoomTrails.Laboratory, RoomTrails.Servers, RoomTrails.Candy,
            RoomTrails.Greenhouse, RoomTrails.Glassroom, RoomTrails.TestChamber, RoomTrails.SiloEntrance,
            RoomTrails.Silo, RoomTrails.Surface, RoomTrails.Micro, RoomTrails.Armory];
        foreach (var room in rooms)
        {
            Assert.InRange(room.Points.Length, 2, 32);
            Assert.Contains(room.Points, p => p.Kind != Landmark.Turn);
            for (int i = 0; i < room.Points.Length; i++)
            {
                var start = room.Points[i];
                Assert.NotEmpty(room.Links[i]);
                Assert.Distinct(room.Links[i].Select(link => link.To));
                foreach (var link in room.Links[i])
                {
                    Assert.InRange(link.Length, .1f, 10f);
                    var end = room.Points[link.To];
                    Assert.InRange(Math.Abs(start.Y - end.Y), 0f, link.Jump ? 3f : 1.7f);
                    if (!link.Jump) Assert.Contains(room.Links[link.To], reverse => !reverse.Jump && reverse.To == i);
                }
            }
        }
        Assert.All(RoomTrails.SiloEntrance.Points, point => Assert.InRange(point.Y, 0f, 2f));
        Assert.All(RoomTrails.Silo.Points, point => Assert.InRange(point.Y, -76f, -70f));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pt00StairsConnectBothFloorsWithoutJumping(bool descend)
    {
        var room = RoomTrails.TestChamber;
        int bottom = Nearest(room, -6.4f, 1, 0);
        int top = Array.FindIndex(room.Points, p => p.Kind == Landmark.Workshop);
        var (from, to) = descend ? (top, bottom) : (bottom, top);
        var plan = new TrailPlan();
        plan.Measure(room, from, false, new Random(23));
        Assert.True(plan.To(to));
        Assert.Equal(from, plan[0]);
        Assert.Equal(to, plan[plan.Count - 1]);
        Assert.True(room.Points[top].Y - room.Points[bottom].Y > 11f);
        for (int i = 1; i < plan.Count; i++)
        {
            float rise = room.Points[plan[i]].Y - room.Points[plan[i - 1]].Y;
            Assert.InRange(descend ? -rise : rise, 0f, 1.2f);
            Assert.False(plan.JumpTo(i));
        }
    }

    [Fact]
    public void ServersDropIsOptionalAndCannotBeClimbedBackwards()
    {
        var room = RoomTrails.Servers;
        int balcony = Nearest(room, 6.5f, 1, 0);
        int stairs = Nearest(room, -6.4f, 1, 0);
        int lower = Array.FindIndex(room.Points, p => p.Kind == Landmark.Shelf);
        var plan = new TrailPlan();
        var random = new Random(47);
        plan.Measure(room, balcony, true, random);
        Assert.True(plan.To(lower));
        int landing = Assert.Single(Enumerable.Range(1, plan.Count - 1), plan.JumpTo);
        Assert.True(room.Points[plan[landing]].Y < room.Points[plan[landing - 1]].Y);
        plan.Measure(room, balcony, false, random);
        Assert.False(plan.To(lower));
        plan.Measure(room, lower, true, random);
        Assert.False(plan.To(balcony));
        Assert.True(plan.To(stairs));
        Assert.DoesNotContain(Enumerable.Range(0, plan.Count), plan.JumpTo);
    }

    [Fact]
    public void GreenhouseStorageStaysReachableWhenGlassRouteIsUnavailable()
    {
        var room = RoomTrails.Greenhouse;
        int entry = Nearest(room, 0, 1, 0);
        int storage = Array.FindIndex(room.Points, p => p.Kind == Landmark.Shelf);
        int glass = Array.FindIndex(room.Points, p => p.Kind == Landmark.Alcove);
        var plan = new TrailPlan();
        var random = new Random(8);
        plan.Measure(room, entry, false, random);
        Assert.True(plan.To(storage));
        Assert.False(plan.To(glass));
        Assert.Equal(storage, plan.Choose(room, random, false, false, false, 1, 0));
        plan.Measure(room, entry, true, random);
        Assert.True(plan.To(glass));
        Assert.Contains(Enumerable.Range(1, plan.Count - 1), plan.JumpTo);
    }

    [Fact]
    public void AgentsCanApproachTheSameDestinationFromEitherSide()
    {
        var servers = RoomTrails.Servers;
        CheckAlternatives(servers, Nearest(servers, 1.6f, -3.5f, -3.8f), Landmark.Shelf,
            p => p.X > 4 && p.Z < 2, p => p.X < 2 && p.Z > 1);
        var silo = RoomTrails.Silo;
        CheckAlternatives(silo, Nearest(silo, 15.8f, -75.35f, .5f), Landmark.Control,
            p => p.X > 25 && p.Z > 4, p => p.X > 25 && p.Z < -4);

        static void CheckAlternatives(RoomTrail room, int fork, Landmark destination,
            Func<TrailPoint, bool> left, Func<TrailPoint, bool> right)
        {
            int goal = Array.FindIndex(room.Points, p => p.Kind == destination);
            var plan = new TrailPlan();
            var random = new Random(106);
            bool sawLeft = false, sawRight = false;
            for (int attempt = 0; attempt < 256; attempt++)
            {
                plan.Measure(room, fork, false, random);
                Assert.True(plan.To(goal));
                var path = Enumerable.Range(0, plan.Count).Select(i => room.Points[plan[i]]).ToArray();
                Assert.Distinct(path);
                sawLeft |= path.Any(left);
                sawRight |= path.Any(right);
            }
            Assert.True(sawLeft && sawRight);
        }
    }

    [Fact]
    public void CheckingAControlRequiresIntentAndAnUncheckedApproach()
    {
        var room = RoomTrails.Surface;
        var plan = new TrailPlan();
        var random = new Random(9);
        int control = Array.FindIndex(room.Points, p => p.Kind == Landmark.Control);
        plan.Measure(room, Nearest(room, 30, -8, -34), false, random);
        Assert.Equal(-1, plan.Choose(room, random, true, true, false, 1, 0));
        Assert.Equal(control, plan.Choose(room, random, false, false, true, 0, 0));
        Assert.Equal(-1, plan.Choose(room, random, false, false, true, 1, 1u << control));
        plan.Measure(room, control, false, random);
        Assert.Equal(-1, plan.Choose(room, random, false, false, true, 1, 0));
    }

    [Fact]
    public void NeedsBiasTheChoiceWithoutMakingItMandatory()
    {
        var room = RoomTrails.Armory;
        var plan = new TrailPlan();
        var random = new Random(914);
        plan.Measure(room, Nearest(room, -2, 1, 0), false, random);
        int workshop = Array.FindIndex(room.Points, p => p.Kind == Landmark.Workshop);
        int shelf = Array.FindIndex(room.Points, p => p.Kind == Landmark.Shelf);
        var armed = Enumerable.Range(0, 512).Select(_ => plan.Choose(room, random, false, true, false, .6f, 0)).ToArray();
        var unarmed = Enumerable.Range(0, 512).Select(_ => plan.Choose(room, random, true, false, false, .6f, 0)).ToArray();
        Assert.True(armed.Count(i => i == shelf) > unarmed.Count(i => i == shelf));
        Assert.True(unarmed.Count(i => i == workshop) > armed.Count(i => i == workshop));
        Assert.Contains(workshop, armed);
        Assert.Contains(shelf, unarmed);
    }

    [Fact]
    public void CuriosityAndNeedCompeteWithCautionCrowdingAndLimitedSpace()
    {
        float baseline = TrailPlan.Interest(.5f, .5f, .7f, false, false, false, false);
        float need = TrailPlan.Interest(.5f, .5f, .7f, true, false, false, false);
        Assert.True(need > baseline);
        Assert.True(TrailPlan.Interest(.9f, .5f, .7f, false, false, false, false) > baseline);
        Assert.True(TrailPlan.Interest(.5f, .9f, .7f, false, false, false, false) < baseline);
        Assert.True(TrailPlan.Interest(.5f, .5f, .7f, true, false, true, false) < need);
        Assert.True(TrailPlan.Interest(.5f, .5f, .7f, true, false, false, true) < need);
        Assert.True(TrailPlan.Interest(1, 0, 1, true, true, false, false) < 1f);
        Assert.True(TrailPlan.Interest(0, 1, 0, false, false, true, true) > 0f);
    }
}

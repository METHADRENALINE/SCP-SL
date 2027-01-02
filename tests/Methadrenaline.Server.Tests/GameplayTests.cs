using Methadrenaline.Server;
using Methadrenaline.Server.Core;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class GameplayTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData(0d, false)]
    [InlineData(-1d, false)]
    [InlineData(double.NaN, false)]
    [InlineData(double.PositiveInfinity, false)]
    [InlineData(3d, true)]
    [InlineData(12d, true)]
    [InlineData(12.1, false)]
    public void SignalDurationSupportsHeadlessServersWithoutAcceptingInvalidKnownDurations(double? duration, bool expected)
        => Assert.Equal(expected, AnnouncementPolicy.IsSafe(duration));

    [Theory]
    [InlineData(1, 1, 0)]
    [InlineData(2, 2, 1)]
    [InlineData(3, 3, 1)]
    [InlineData(4, 4, 1)]
    [InlineData(5, 5, 1)]
    [InlineData(6, 6, 1)]
    [InlineData(7, 7, 2)]
    [InlineData(9, 9, 2)]
    [InlineData(10, 10, 3)]
    [InlineData(15, 15, 3)]
    [InlineData(16, 16, 4)]
    [InlineData(24, 24, 4)]
    [InlineData(25, 25, 5)]
    [InlineData(29, 29, 5)]
    [InlineData(30, 30, 6)]
    [InlineData(255, 255, 6)]
    [InlineData(30, 5, 5)]
    [InlineData(30, 1, 1)]
    [InlineData(10, 2, 2)]
    [InlineData(5, 1, 1)]
    [InlineData(6, 0, 0)]
    public void PlayerThresholdAndOptOutCap(int players, int willing, int expected)
        => Assert.Equal(expected, RolePolicy.ScpCount(players, willing));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullTeamAllowsShyGuyAndComputerWithoutForcingSeasonalRoles(bool seasonal)
    {
        const int computer = 7, shyGuy = 9, skeleton = 23;
        int[] roster = { 0, 3, 5, computer, shyGuy, 16, skeleton };
        bool NativeAllows(int role, IReadOnlyCollection<int> previous) => role switch
        {
            computer => previous.Count > 0 && !previous.Contains(shyGuy),
            shyGuy => previous.Count > 0 && !previous.Contains(computer),
            skeleton => seasonal,
            _ => true,
        };

        var teams = RolePolicy.FindLargestTeams(RolePolicy.ScpCount(50, 50), roster, NativeAllows, (shyGuy, computer));
        Assert.All(teams, team => Assert.Equal(6, team.Distinct().Count()));
        Assert.Equal(seasonal, teams.Any(team => team.Contains(skeleton)));
        Assert.Contains(teams, team => team.Contains(computer) && team.Contains(shyGuy));

        var ballots = Enumerable.Repeat<IReadOnlyDictionary<int, int>>(
            new Dictionary<int, int> { [computer] = 5, [shyGuy] = 5 }, 6).ToArray();
        var result = RolePolicy.Allocate(ballots, teams, new Random(2));
        Assert.Contains(computer, result.Values);
        Assert.Contains(shyGuy, result.Values);
    }

    [Fact]
    public void ShyGuyAndComputerCanShareTwoSlotsButCannotBypassSoloRules()
    {
        const int computer = 7, shyGuy = 9;
        int[] roster = { computer, shyGuy };
        var pair = (shyGuy, computer);
        Assert.Equal(new[] { shyGuy, computer }, Assert.Single(RolePolicy.FindLargestTeams(2, roster, (_, _) => false, pair)));
        Assert.Empty(Assert.Single(RolePolicy.FindLargestTeams(1, roster, (_, _) => false, pair)));
        Assert.Empty(Assert.Single(RolePolicy.FindLargestTeams(2, roster, (_, _) => false)));
        Assert.Empty(Assert.Single(RolePolicy.FindLargestTeams(2, new[] { shyGuy, 3 }, (_, _) => false, pair)));
    }

    [Theory]
    [InlineData(0, 5, 1, 1)]
    [InlineData(1, 4, 1, 2)]
    [InlineData(2, 6, 1, 3)]
    [InlineData(1, 16, 3, 8)]
    [InlineData(1, 25, 4, 12)]
    [InlineData(2, 9, 2, 5)]
    public void NextTeamUpgradeUsesLivingRoster(int level, int humans, int scps, int cost)
        => Assert.Equal(cost, ScpUpgradeCost.Next(level, humans, scps));

    [Fact]
    public void FourPreferencesCanRequireACompletelyDifferentSpawnOrder()
    {
        var ballots = Enumerable.Range(1, 4)
            .Select(id => (IReadOnlyDictionary<int, int>)new Dictionary<int, int> { [id] = 5 }).ToArray();
        for (int seed = 0; seed < 25; seed++)
        {
            var result = AllocateRoles(ballots, new[] { 5, 4, 3, 2, 1 }, new Random(seed),
                (r, prev) => r == 1 || prev.Contains(r - 1));
            Assert.Equal(new[] { 1, 2, 3, 4 }, Enumerable.Range(0, 4).Select(i => result[i]));
        }
    }

    [Fact]
    public void DifferentFirstChoicesAreRespected()
    {
        var result = AllocateRoles(Ballots((5, 0, -5), (0, 5, -5)), new[] { 1, 2, 3 }, new Random(42));
        Assert.Equal(1, result[0]);
        Assert.Equal(2, result[1]);
    }

    [Fact]
    public void SharedFirstChoiceUsesFairCoinAndLoserGetsSecondChoice()
    {
        int firstWins = 0;
        var random = new Random(1129);
        for (int i = 0; i < 10000; i++)
        {
            var result = AllocateRoles(Ballots((5, 3, -5), (5, -5, 3)), new[] { 1, 2, 3 }, random);
            Assert.Equal(2, result.Values.Distinct().Count());
            if (result[0] == 1) { firstWins++; Assert.Equal(3, result[1]); }
            else { Assert.Equal(1, result[1]); Assert.Equal(2, result[0]); }
        }
        Assert.InRange(firstWins, 4750, 5250);
    }

    [Fact]
    public void UnavailablePreferencesFallThroughWithoutDuplicateRoles()
    {
        var result = AllocateRoles(Ballots((5, 4, 3), (5, 4, 3)), new[] { 1, 2, 3 }, new Random(15), (role, _) => role != 2);
        Assert.Equal(new[] { 1, 3 }, result.Values.Order().ToArray());
    }

    [Fact]
    public void NativePairConstraintsAreAppliedBeforeAssignment()
    {
        var result = AllocateRoles(Ballots((5, 4, 3), (5, 4, 3)), new[] { 1, 2, 3 }, new Random(15),
            (role, used) => !(role == 2 && used.Contains(1) || role == 1 && used.Contains(2)));
        Assert.False(result.Values.Contains(1) && result.Values.Contains(2));
    }

    [Fact]
    public void EmptyOrInsufficientPoolFailsBeforeAnyRolesAreCommitted()
        => Assert.Throws<InvalidOperationException>(() => AllocateRoles(Ballots((5, 0, 0), (5, 0, 0)), new[] { 1 }, new Random(1)));

    [Fact]
    public void SupportScpCanWinFirstPreferenceWhenCompanionSpawnsFirst()
    {
        var random = new Random(40);
        int wins = 0;
        for (int i = 0; i < 1000; i++)
        {
            var result = AllocateRoles(Ballots((4, 5, -5), (4, 5, -5)), new[] { 1, 2, 3 }, random,
                (role, previous) => role != 2 || previous.Contains(1));
            Assert.Equal(new[] { 1, 2 }, result.Values.Order().ToArray());
            if (result[0] == 2) wins++;
        }
        Assert.InRange(wins, 440, 560);
    }

    [Fact]
    public void LoneScpCannotBeSupportRoleRequiringCompanion()
    {
        var result = AllocateRoles(Ballots((4, 5, -5)), new[] { 1, 2, 3 }, new Random(2),
            (role, previous) => role != 2 || previous.Contains(1));
        Assert.Equal(1, result[0]);
    }

    [Fact]
    public void CleanupRestoresInReverseOrderAndContinuesAfterFailure()
    {
        var calls = new List<int>();
        var errors = new List<Exception>();
        var scope = new RestorationScope(errors.Add);
        scope.Add(() => calls.Add(1));
        scope.Add(() => throw new InvalidOperationException("test failure"));
        scope.Add(() => calls.Add(3));
        scope.Dispose();
        scope.Dispose();
        Assert.Equal(new[] { 3, 1 }, calls);
        Assert.Single(errors);
        Assert.Equal(0, scope.Count);
        Assert.Throws<ObjectDisposedException>(() => scope.Add(() => { }));
    }

    [Fact]
    public void InvalidConfigCannotEnableUnboundedOrZeroGravityEvents()
    {
        var config = new Config { GravityMultiplier = -50, EventDuration = float.PositiveInfinity, MinimumChaosGap = -1, MaximumChaosGap = float.NaN };
        config.Validate();
        Assert.InRange(config.GravityMultiplier, 0.35f, 0.8f);
        Assert.InRange(config.EventDuration, 5, 40);
        Assert.True(config.MaximumChaosGap >= config.MinimumChaosGap);
        config.MinimumChaosGap = 600;
        config.MaximumChaosGap = float.NaN;
        config.Validate();
        Assert.True(config.MaximumChaosGap >= config.MinimumChaosGap);
    }

    private static IReadOnlyDictionary<int, int>[] Ballots(params (int A, int B, int C)[] entries)
        => entries.Select(e => (IReadOnlyDictionary<int, int>)new Dictionary<int, int> { [1] = e.A, [2] = e.B, [3] = e.C }).ToArray();

    private static IReadOnlyDictionary<int, int> AllocateRoles(
        IReadOnlyList<IReadOnlyDictionary<int, int>> preferences,
        IReadOnlyList<int> roles,
        Random random,
        Func<int, IReadOnlyCollection<int>, bool>? allowed = null)
        => RolePolicy.Allocate(preferences, RolePolicy.FindLargestTeams(preferences.Count, roles, allowed), random);
}

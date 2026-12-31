using System;
using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class WarheadDecisionTests
{
    private sealed class Roll(double value) : Random
    {
        public override double NextDouble() => value;
    }

    [Fact]
    public void CardHolderCanInvestigateWithoutWitnessingTheLever()
    {
        WarheadDecision decision = default;
        Assert.True(decision.CheckPanel(true, false, false, 120, .5f, .5f, 1, new Roll(.6)));
    }

    [Fact]
    public void NoCardMeansOnlyACloseByCheckUnlessAnOpenPanelWasObserved()
    {
        WarheadDecision decision = default;
        var willing = new Roll(0);
        Assert.False(decision.CheckPanel(false, false, false, 90, 1, 1, 1, willing));
        Assert.True(decision.CheckPanel(false, false, false, 14, 1, 1, 1, willing));
        Assert.False(decision.CheckPanel(false, true, false, 2, 1, 1, 1, willing));
        Assert.True(decision.CheckPanel(false, false, true, 2, 1, 1, 1, willing));
    }

    [Fact]
    public void ADeclinedDetourIsNotRolledEveryTickButANewCardCanChangeTheDecision()
    {
        WarheadDecision decision = default;
        Assert.False(decision.CheckPanel(false, false, false, 20, .1f, 1, 1, new Roll(.85)));
        decision.ResetProgress();
        Assert.False(decision.CheckPanel(false, false, false, 10, .1f, 1, 1, new Roll(0)));
        Assert.True(decision.CheckPanel(true, true, false, 10, .1f, 1, 1, new Roll(.5)));
    }

    [Fact]
    public void AHealthyDaringExplorerIsMoreLikelyToMakeTheSameDetour()
    {
        WarheadDecision daring = default, hurt = default, cautious = default;
        var roll = new Roll(.7);
        Assert.True(daring.CheckPanel(true, false, false, 80, 1, 1, 1, roll));
        Assert.False(hurt.CheckPanel(true, false, false, 80, 1, 1, .2f, roll));
        Assert.False(cautious.CheckPanel(true, false, false, 80, 0, 0, 1, roll));
    }

    [Fact]
    public void ProgressAndSuccessfulControlsRenewTheDeadlineButOscillationDoesNot()
    {
        WarheadDecision decision = default;
        Assert.True(decision.MakingProgress(62, 1));
        Assert.True(decision.MakingProgress(31, 8));
        Assert.True(decision.MakingProgress(3, 15));
        Assert.False(decision.MakingProgress(2.8f, 25));
        decision.ResetProgress();
        Assert.True(decision.MakingProgress(1.7f, 26));
        Assert.False(decision.MakingProgress(1.7f, 32));
    }
}

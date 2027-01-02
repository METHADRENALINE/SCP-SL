using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class AgentFacilityDecisionTests
{
    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 0)]
    [InlineData(true, false, 1)]
    [InlineData(true, true, 2)]
    public void GeneratorCoverPrecedesEitherSwitch(bool open, bool defend, int button)
    {
        Assert.Equal(button, AgentFacilityDecision.GeneratorControl(open, defend));
    }

    [Fact]
    public void GuardsPreferCheckingTheArmoryWithoutMakingTheDetourMandatory()
    {
        float guard = AgentFacilityDecision.CheckpointInterest(true, false, false, .6f);
        float other = AgentFacilityDecision.CheckpointInterest(false, false, false, .6f);
        Assert.True(guard > other);
        Assert.True(guard < AgentFacilityDecision.CheckpointInterest(true, true, false, .6f));
        Assert.True(guard > AgentFacilityDecision.CheckpointInterest(true, false, true, .6f));
        Assert.InRange(AgentFacilityDecision.CheckpointInterest(true, true, false, 1f), .7f, .95f);
    }

    [Fact]
    public void HidingBehindDoorsDependsOnThePursuerAndEquipment()
    {
        float cautious = AgentFacilityDecision.ShelterChance(1f, 0f, false, false);
        Assert.InRange(cautious, .5f, .9f);
        Assert.True(cautious > AgentFacilityDecision.ShelterChance(1f, 0f, true, false));
        Assert.True(cautious > AgentFacilityDecision.ShelterChance(.1f, 1f, false, false));
        Assert.Equal(0f, AgentFacilityDecision.ShelterChance(1f, 0f, false, true));
    }

    [Theory]
    [InlineData(2.04f, -.8f, -8.77f, false, true)]
    [InlineData(-.8f, 2.04f, -8.77f, false, true)]
    [InlineData(-2, -1, 5, false, false)]
    [InlineData(2, 1, 5, false, false)]
    [InlineData(-2, .05f, 4, true, false)]
    [InlineData(.3f, 1, .2f, true, true)]
    [InlineData(.3f, 1, 4, true, false)]
    [InlineData(.9f, 1, .2f, true, false)]
    public void PursuitUsesTheArmoryDoorOnlyAcrossTheWallAndClearsTheFrame(
        float depth, float targetDepth, float lateral, bool crossing, bool required)
    {
        Assert.Equal(required, AgentFacilityDecision.AcrossArmory(depth, targetDepth, lateral, crossing));
    }

    [Fact]
    public void NoRevengeForAnUnseenDropOrAnUnseenPickup()
    {
        const int witnesses = 1 << 2 | 1 << 7;
        for (int slot = 0; slot < 8; slot++)
        {
            Assert.Equal(slot is 2 or 7, AgentFacilityDecision.WitnessedTheft(witnesses, slot, true, true, true));
            Assert.False(AgentFacilityDecision.WitnessedTheft(witnesses, slot, false, true, true));
            Assert.False(AgentFacilityDecision.WitnessedTheft(witnesses, slot, true, false, true));
            Assert.False(AgentFacilityDecision.WitnessedTheft(witnesses, slot, true, true, false));
        }
    }

    [Fact]
    public void APartnerAtAWorkingMachineRaisesTheChanceOfWaitingWithoutForcingIt()
    {
        float stranger = AgentFacilityDecision.WatchPartnerChance(.5f, .8f, false, false);
        float partner = AgentFacilityDecision.WatchPartnerChance(.5f, .8f, true, false);
        float running = AgentFacilityDecision.WatchPartnerChance(.5f, .8f, true, true);
        Assert.True(0 < stranger && stranger < partner && partner < running && running < 1);
        Assert.True(AgentFacilityDecision.WatchPartnerChance(1, 1, true, true) < 1);
    }

    [Fact]
    public void PocketPreferenceNeverExcludesAVisiblePassage()
    {
        float remembered = AgentFacilityDecision.PocketWeight(1f, 0f, .2f, true);
        float firstVisit = AgentFacilityDecision.PocketWeight(1f, 0f, .2f, false);
        float otherSide = AgentFacilityDecision.PocketWeight(.35f, -1f, .2f, false);
        Assert.True(remembered > firstVisit && firstVisit > otherSide && otherSide > 0);
    }

    [Fact]
    public void AccessIsProtectedWhenThereIsAWorseCardToExperimentWith()
    {
        Assert.False(AgentFacilityDecision.MayRefine(false, false, false, false));
        Assert.False(AgentFacilityDecision.MayRefine(true, true, false, true));
        Assert.False(AgentFacilityDecision.MayRefine(true, false, true, true));
        Assert.True(AgentFacilityDecision.MayRefine(true, false, false, true));
        Assert.True(AgentFacilityDecision.MayRefine(true, true, true, false));
    }

    [Fact]
    public void AmbitiousPlayersPreferTheLastStepOverStartingOver()
    {
        int manager = AgentFacilityDecision.RefinementPriority(1, true, false, false);
        int coordinator = AgentFacilityDecision.RefinementPriority(2, true, true, true);
        int scientist = AgentFacilityDecision.RefinementPriority(3, true, true, true);
        int unknown = AgentFacilityDecision.RefinementPriority(0, true, true, true);
        Assert.True(manager > coordinator && coordinator > scientist && scientist > unknown);
    }

    [Fact]
    public void CautiousPlayersCanKeepTheirOnlyGateCard()
    {
        Assert.Equal(0, AgentFacilityDecision.RefinementPriority(1, false, false, false));
        Assert.True(AgentFacilityDecision.RefinementPriority(3, false, true, false) >
            AgentFacilityDecision.RefinementPriority(1, false, false, true));
    }

    [Fact]
    public void OneMoreCycleIsAttractiveButNeverMandatory()
    {
        Assert.True(AgentFacilityDecision.ContinueRefiningChance(.4f, true, true) >
            AgentFacilityDecision.ContinueRefiningChance(.4f, true, false));
        Assert.InRange(AgentFacilityDecision.ContinueRefiningChance(1f, true, true), .9f, .99f);
    }

    [Fact]
    public void RiskierSettingRequiresASpareAndAnEmptyQueue()
    {
        Assert.Equal(0f, AgentFacilityDecision.ExperimentChance(false, true, 1, 0));
        Assert.Equal(0f, AgentFacilityDecision.ExperimentChance(true, false, 1, 0));
        float chance = AgentFacilityDecision.ExperimentChance(true, true, .9f, .1f);
        Assert.InRange(chance, .1f, .5f);
        Assert.True(chance > AgentFacilityDecision.ExperimentChance(true, true, .9f, .9f));
    }

    [Fact]
    public void MedicineRequiresSafetyAnAvailableMedkitAndSpaceForTheResult()
    {
        Assert.Equal(0f, AgentFacilityDecision.MedicineChance(false, true, true, 1, 1, 1));
        Assert.Equal(0f, AgentFacilityDecision.MedicineChance(true, false, true, 1, 1, 1));
        Assert.Equal(0f, AgentFacilityDecision.MedicineChance(true, true, false, 1, 1, 1));
        float low = AgentFacilityDecision.MedicineChance(true, true, true, 0, 0, 0);
        float high = AgentFacilityDecision.MedicineChance(true, true, true, 1, 1, 1);
        Assert.True(low > 0 && low < high && high < 1);
    }

    [Fact]
    public void AnExtraCardNeverRisksTheGroupOrTheOnlyBackupAccess()
    {
        Assert.Equal(0f, AgentFacilityDecision.SpareCardChance(false, true, true, true, 1, 0));
        Assert.Equal(0f, AgentFacilityDecision.SpareCardChance(true, false, true, true, 1, 0));
        Assert.Equal(0f, AgentFacilityDecision.SpareCardChance(true, true, false, true, 1, 0));
        float ambitious = AgentFacilityDecision.SpareCardChance(true, true, true, true, 1, 0);
        Assert.InRange(ambitious, .5f, .9f);
        Assert.True(ambitious > AgentFacilityDecision.SpareCardChance(true, true, true, false, 1, 0));
        Assert.True(ambitious > AgentFacilityDecision.SpareCardChance(true, true, true, true, 1, 1));
    }

    [Fact]
    public void DeniedAttemptsBlockOnlyTheSameControlInTheSameState()
    {
        var target = new object();
        var attempts = new AgentFacilityDecision.Attempts();
        for (int second = 0; second < 3; second++)
        {
            Assert.True(attempts.CanTry(target, 1, second));
            attempts.Failed(target, 1, second);
        }
        Assert.False(attempts.CanTry(target, 1, 3f));
        Assert.True(attempts.CanTry(target, 2, 3f));
        Assert.True(attempts.CanTry(new object(), 1, 3f));
        Assert.True(attempts.CanTry(target, 1, 22f));
    }
}

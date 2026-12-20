using AwesomeAssertions;
using PlexCleaner;
using Xunit;

namespace PlexCleanerTests;

[Collection("Sequential")]
public sealed class LifetimeExitDecisionTests
{
    [Fact]
    public void Decide_No_Fault_Returns_Result()
    {
        Lifetime lifetime = new();

        _ = lifetime.Decide(0).Should().Be(0);
        _ = lifetime.Exit().Should().Be(0);
    }

    [Fact]
    public void Decide_Fault_Before_Decision_Returns_Error()
    {
        Lifetime lifetime = new();
        lifetime.Fault(new InvalidOperationException("synthetic"));

        _ = lifetime.Decide(0).Should().Be(Lifetime.ErrorExitCode);
        _ = lifetime.Exit().Should().Be(Lifetime.ErrorExitCode);
    }

    [Fact]
    public void Decide_Fault_Between_Signal_Exchange_And_Fault_Read_Returns_Error()
    {
        Lifetime lifetime = new();
        lifetime.DecisionWindowHook = () =>
            lifetime.Fault(new InvalidOperationException("synthetic"));

        _ = lifetime.Decide(0).Should().Be(Lifetime.ErrorExitCode);
        _ = lifetime.Exit().Should().Be(Lifetime.ErrorExitCode);
    }

    [Fact]
    public void Decide_Fault_After_Decision_Keeps_The_Decision_For_Log_And_Exit()
    {
        Lifetime lifetime = new();

        int logged = lifetime.Decide(0);
        lifetime.Fault(new InvalidOperationException("synthetic"));

        _ = logged.Should().Be(0);
        _ = lifetime.Decide(0).Should().Be(logged);
        _ = lifetime.Exit().Should().Be(logged);
    }
}

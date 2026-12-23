using Aegis.Policy;
using Aegis.SharedContracts;
using Xunit;

namespace Aegis.UnitTests;

public sealed class TargetRegistryTests
{
    private static readonly DateTimeOffset T0 = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ExactMatch_WithSigner_Succeeds()
    {
        var registry = new TargetRegistry();
        registry.Register(new TargetPolicy("p1", "Browser", @"C:\Program Files\App\browser.exe", "THUMB-ABC"));

        var candidate = new ProcessInstanceId(1001, T0, @"c:/program files/app/browser.exe", "thumb-abc");
        var result = registry.ValidateCandidate(candidate);

        Assert.True(result.IsMatch);
        Assert.Equal("exact_policy_match", result.ReasonCode);
    }

    [Fact]
    public void SameNameLookalike_DifferentPath_IsRejected()
    {
        var registry = new TargetRegistry();
        registry.Register(new TargetPolicy("p1", "Browser", @"C:\Program Files\App\browser.exe"));

        var lookalike = new ProcessInstanceId(1002, T0, @"C:\Users\Public\Temp\browser.exe");
        var result = registry.ValidateCandidate(lookalike);

        Assert.False(result.IsMatch);
        Assert.Equal("path_not_in_policy", result.ReasonCode);
    }

    [Fact]
    public void PidReuse_DifferentCreationTime_IsRejected()
    {
        var registry = new TargetRegistry();
        registry.Register(new TargetPolicy("p1", "Browser", @"C:\Program Files\App\browser.exe"));

        var bound = new ProcessInstanceId(1001, T0, @"C:\Program Files\App\browser.exe");
        var reused = new ProcessInstanceId(1001, T0.AddSeconds(5), @"C:\Program Files\App\browser.exe");
        var result = registry.ValidateCandidate(reused, bound);

        Assert.False(result.IsMatch);
        Assert.Equal("pid_reuse_detected", result.ReasonCode);
    }

    [Fact]
    public void SignerMismatch_AndMissingSigner_AreRejected()
    {
        var registry = new TargetRegistry();
        registry.Register(new TargetPolicy("p1", "Browser", @"C:\Program Files\App\browser.exe", "THUMB-GOOD"));

        var wrongSigner = new ProcessInstanceId(1001, T0, @"C:\Program Files\App\browser.exe", "THUMB-BAD");
        var missingSigner = new ProcessInstanceId(1001, T0, @"C:\Program Files\App\browser.exe", null);

        Assert.False(registry.ValidateCandidate(wrongSigner).IsMatch);
        Assert.Equal("signer_mismatch", registry.ValidateCandidate(wrongSigner).ReasonCode);

        Assert.False(registry.ValidateCandidate(missingSigner).IsMatch);
        Assert.Equal("signer_missing", registry.ValidateCandidate(missingSigner).ReasonCode);
    }
}

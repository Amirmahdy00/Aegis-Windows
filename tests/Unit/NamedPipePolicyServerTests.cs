using Aegis.PolicyService;
using Aegis.SharedContracts;
using Xunit;

namespace Aegis.UnitTests;

public sealed class NamedPipePolicyServerTests
{
    private sealed class FakeControlPlane : IPolicyControlPlane
    {
        public PolicyControlResult GetPolicyState(AuthenticatedCaller caller) =>
            new(true, "ok", new PolicyStateSnapshot(1, [], [], DateTimeOffset.UtcNow));

        public PolicyControlResult UpdatePolicyState(AuthenticatedCaller caller, PolicyStateSnapshot proposedState) =>
            new(true, "updated", proposedState);

        public HealthState GetHealthStatus(AuthenticatedCaller caller) =>
            new(ComponentHealth.Healthy, false, false, false, 0, "ok", DateTimeOffset.UtcNow);
    }

    [Fact]
    public void Dispatcher_RejectsNonAdminWrite_AndDisallowsUnknownCommands()
    {
        var dispatcher = new PolicyControlDispatcher(new FakeControlPlane());
        var standardUser = new AuthenticatedCaller("S-1-5-21-1000", IsLocalAdmin: false, IsSameUserSession: true);
        var adminUser = new AuthenticatedCaller("S-1-5-21-500", IsLocalAdmin: true, IsSameUserSession: true);
        var snapshot = new PolicyStateSnapshot(1, [], [], DateTimeOffset.UtcNow);

        Assert.True(dispatcher.Dispatch(standardUser, new PolicyIpcRequest("get_policy_state")).Accepted);
        Assert.False(dispatcher.Dispatch(standardUser, new PolicyIpcRequest("update_policy_state", snapshot)).Accepted);
        Assert.Equal("unauthorized_write_requires_admin", dispatcher.Dispatch(standardUser, new PolicyIpcRequest("update_policy_state", snapshot)).ReasonCode);

        Assert.True(dispatcher.Dispatch(adminUser, new PolicyIpcRequest("update_policy_state", snapshot)).Accepted);

        var killAttempt = dispatcher.Dispatch(adminUser, new PolicyIpcRequest("kill_process"));
        Assert.False(killAttempt.Accepted);
        Assert.Equal("unknown_or_disallowed_command", killAttempt.ReasonCode);
    }
}

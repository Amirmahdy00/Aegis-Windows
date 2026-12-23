using Aegis.SessionAgent;
using Aegis.Storage;
using Xunit;

namespace Aegis.UnitTests;

public sealed class StartupRegistrationHelperTests
{
    [Fact]
    public void NonWindows_ReturnsUnsupportedCleanly()
    {
        var helper = new StartupRegistrationHelper();
        if (OperatingSystem.IsWindows())
        {
            Assert.True(helper.IsSupported);
            return;
        }

        Assert.False(helper.IsSupported);
        Assert.False(helper.IsEnabled(StartupRegistrationHelper.DefaultEntryName));
        var result = helper.SetEnabled(StartupRegistrationHelper.DefaultEntryName, "/tmp/fake", true);
        Assert.False(result.Succeeded);
        Assert.Equal("startup_registration_requires_windows", result.ReasonCode);
    }

    [Fact]
    public void StartWithWindows_DefaultsFalse_AndRoundTrips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"aegis-startup-{Guid.NewGuid():N}.json");
        try
        {
            var store = new JsonConfigStore(path);
            var defaults = AegisUserConfig.CreateConservativeDefaults();
            Assert.False(defaults.StartWithWindows);

            store.Save(defaults with { StartWithWindows = true });
            var loaded = store.Load();
            Assert.True(loaded.IsValid);
            Assert.True(loaded.Config!.StartWithWindows);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}

using Aegis.SharedContracts;
using Aegis.Storage;
using Xunit;

namespace Aegis.UnitTests;

public sealed class JsonConfigStoreTests
{
    private static string NewTempPath() => Path.Combine(Path.GetTempPath(), $"aegis-cfg-{Guid.NewGuid():N}.json");

    [Fact]
    public void SaveAndLoad_RoundTripsTargetsAndWindows()
    {
        var path = NewTempPath();
        try
        {
            var store = new JsonConfigStore(path);
            var cfg = AegisUserConfig.CreateConservativeDefaults() with
            {
                Targets = [new TargetPolicy("t1", "Browser", @"C:\APP\BROWSER.EXE", "SIGN-1")],
                ScheduleWindows = [new ScheduleWindowConfig("w1", "09:00", "17:00", [DayOfWeek.Monday, DayOfWeek.Tuesday], "UTC")]
            };

            store.Save(cfg);
            var loaded = store.Load();

            Assert.True(loaded.IsValid);
            Assert.NotNull(loaded.Config);
            Assert.Single(loaded.Config!.Targets);
            Assert.Single(loaded.Config.ScheduleWindows);
            Assert.Equal("09:00", loaded.Config.ScheduleWindows[0].StartLocal);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MalformedJson_FailsClosed()
    {
        var path = NewTempPath();
        try
        {
            File.WriteAllText(path, "{ broken json");
            var loaded = new JsonConfigStore(path).Load();

            Assert.False(loaded.IsValid);
            Assert.Null(loaded.Config);
            Assert.Equal("config_malformed_json_fail_closed", loaded.ReasonCode);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void EqualStartAndEndWindow_FailsValidation()
    {
        var cfg = AegisUserConfig.CreateConservativeDefaults() with
        {
            ScheduleWindows = [new ScheduleWindowConfig("bad", "10:00", "10:00", [DayOfWeek.Monday], "UTC")]
        };

        var error = JsonConfigStore.Validate(cfg);
        Assert.NotNull(error);
    }
}

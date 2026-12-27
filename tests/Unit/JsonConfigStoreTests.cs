using Aegis.SharedContracts;
using Aegis.Storage;
using Xunit;

namespace Aegis.UnitTests;

public sealed class JsonConfigStoreTests
{
    private static string NewTempPath() => Path.Combine(Path.GetTempPath(), $"aegis-cfg-{Guid.NewGuid():N}.json");

    [Fact]
    public void FirstRun_MissingConfig_ReturnsValidConservativeDefaults()
    {
        var path = NewTempPath();
        var loaded = new JsonConfigStore(path).Load();

        Assert.True(loaded.IsValid);
        Assert.NotNull(loaded.Config);
        Assert.Equal("defaults_created_in_memory", loaded.ReasonCode);
        Assert.Equal(0.5, loaded.Config!.PositiveThresholdPlaceholder);
        Assert.Empty(loaded.Config.Targets);
        Assert.Empty(loaded.Config.ScheduleWindows);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsTargetsWindowsAndSettings()
    {
        var path = NewTempPath();
        try
        {
            var store = new JsonConfigStore(path);
            var cfg = AegisUserConfig.CreateConservativeDefaults() with
            {
                PositiveThresholdPlaceholder = 0.91,
                ConfirmationCountPlaceholder = 4,
                GracePeriodMsPlaceholder = 4500,
                AuditRetentionDaysPlaceholder = 21,
                Targets = [new TargetPolicy("t1", "Browser", @"C:\APP\BROWSER.EXE", "SIGN-1")],
                ScheduleWindows = [new ScheduleWindowConfig("w1", "09:00", "17:00", [DayOfWeek.Monday, DayOfWeek.Tuesday], "UTC")]
            };

            store.Save(cfg);
            var loaded = store.Load();

            Assert.True(loaded.IsValid);
            Assert.NotNull(loaded.Config);
            Assert.Equal(0.91, loaded.Config!.PositiveThresholdPlaceholder);
            Assert.Equal(4, loaded.Config.ConfirmationCountPlaceholder);
            Assert.Equal(4500, loaded.Config.GracePeriodMsPlaceholder);
            Assert.Equal(21, loaded.Config.AuditRetentionDaysPlaceholder);
            Assert.Single(loaded.Config.Targets);
            Assert.Single(loaded.Config.ScheduleWindows);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void InvalidSettingsRanges_AreRejected()
    {
        var badThreshold = AegisUserConfig.CreateConservativeDefaults() with { PositiveThresholdPlaceholder = 1.5 };
        var badConfirm = AegisUserConfig.CreateConservativeDefaults() with { ConfirmationCountPlaceholder = 0 };
        var badRetention = AegisUserConfig.CreateConservativeDefaults() with { AuditRetentionDaysPlaceholder = -1 };

        Assert.NotNull(JsonConfigStore.Validate(badThreshold));
        Assert.NotNull(JsonConfigStore.Validate(badConfirm));
        Assert.NotNull(JsonConfigStore.Validate(badRetention));
    }

    [Fact]
    public void AddAndRemove_TargetAndWindow_PersistCleanly()
    {
        var path = NewTempPath();
        try
        {
            var store = new JsonConfigStore(path);
            var cfg = AegisUserConfig.CreateConservativeDefaults();

            cfg = store.AddOrUpdateTarget(cfg, new TargetPolicy("t1", "App", @"c:/app/test.exe"));
            Assert.Single(cfg.Targets);
            Assert.Equal(@"C:\APP\TEST.EXE", cfg.Targets[0].NormalizedExecutablePath);

            cfg = store.AddOrUpdateWindow(cfg, new ScheduleWindowConfig("w1", "08:00", "12:00", [DayOfWeek.Monday], "UTC"));
            Assert.Single(cfg.ScheduleWindows);

            cfg = store.RemoveTarget(cfg, "t1");
            cfg = store.RemoveWindow(cfg, "w1");
            Assert.Empty(cfg.Targets);
            Assert.Empty(cfg.ScheduleWindows);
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

    [Fact]
    public void PathNormalizer_NormalizesSlashesCasingAndTrailingSeparators()
    {
        var a = PathNormalizer.NormalizeExecutablePath(@"  c:/Program Files/App/app.exe\  ");
        var b = PathNormalizer.NormalizeExecutablePath(@"C:\PROGRAM FILES\APP\APP.EXE");
        Assert.Equal(b, a);
    }
}

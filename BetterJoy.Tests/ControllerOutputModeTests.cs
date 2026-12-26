using System;
using System.IO;
using BetterJoy.Config;
using BetterJoy.Controller.Mapping;
using Xunit;

namespace BetterJoy.Tests;

[Collection("SettingsPath")]
public sealed class ControllerOutputModeTests
{
    [Fact]
    public void ResolveGlobalOutputMode_DefaultsToXbox360_AndRespectsLegacyAndExplicitModes()
    {
        var cfg = new ControllerConfig((BetterJoy.Logging.ILogger?)null);
        Assert.Equal(ControllerOutputMode.Xbox360, cfg.ResolveGlobalOutputMode());

        cfg.ShowAsXInput = false;
        cfg.ShowAsDs4 = true;
        Assert.Equal(ControllerOutputMode.DualShock4, cfg.ResolveGlobalOutputMode());

        cfg.ShowAsDs4 = false;
        Assert.Equal(ControllerOutputMode.None, cfg.ResolveGlobalOutputMode());

        cfg.OutputMode = "switchpro";
        Assert.Equal(ControllerOutputMode.SwitchPro, cfg.ResolveGlobalOutputMode());

        cfg.OutputMode = "dualsense";
        Assert.Equal(ControllerOutputMode.DualSense, cfg.ResolveGlobalOutputMode());

        cfg.OutputModeOverride = ControllerOutputMode.DualShock4;
        Assert.Equal(ControllerOutputMode.DualShock4, cfg.EffectiveOutputMode);
    }

    [Fact]
    public void ControllerModeStore_RoundTripsNormalizedKeys()
    {
        var prevPath = Settings.SettingsPath;
        var tempDir = Path.Combine(Path.GetTempPath(), $"betterjoy-mode-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            Settings.SettingsPath = Path.Combine(tempDir, "settings");
            ControllerModeStore.SetOverride("AA:BB:CC:DD:EE:FF", ControllerOutputMode.SwitchPro);
            Assert.Equal(ControllerOutputMode.SwitchPro, ControllerModeStore.GetOverride("aabbccddeeff"));

            ControllerModeStore.SetOverride("aa:bb:cc:dd:ee:ff", null);
            Assert.Null(ControllerModeStore.GetOverride("AA:BB:CC:DD:EE:FF"));
        }
        finally
        {
            Settings.SettingsPath = prevPath;
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}

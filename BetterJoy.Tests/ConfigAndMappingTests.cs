using System;
using System.IO;
using BetterJoy.Controller.Mapping;
using BetterJoy.Linux.Config;
using Xunit;

namespace BetterJoy.Tests;

public sealed class ConfigAndMappingTests
{
    [Fact]
    public void JsonConfigProvider_PersistsAndReloadsValues()
    {
        var tmpPath = Path.Combine(Path.GetTempPath(), $"betterjoy-test-{Guid.NewGuid():N}.json");
        try
        {
            var provider = new JsonConfigProvider(tmpPath);
            Assert.Equal("26760", provider.GetValue("Port"));
            Assert.Equal("true", provider.GetValue("ShowAsXInput"));

            provider.SetValue("SwapAB", "true");
            provider.SetValue("GyroToJoyOrMouse", "mouse");

            var reloaded = new JsonConfigProvider(tmpPath);
            Assert.Equal("true", reloaded.GetValue("SwapAB"));
            Assert.Equal("mouse", reloaded.GetValue("GyroToJoyOrMouse"));
        }
        finally
        {
            if (File.Exists(tmpPath)) File.Delete(tmpPath);
        }
    }

    [Fact]
    public void OutputControllerInputStates_DetectChangesCorrectly()
    {
        var a = new OutputControllerXbox360InputState { A = true, AxisLeftX = 100 };
        var b = new OutputControllerXbox360InputState { A = true, AxisLeftX = 100 };
        var c = new OutputControllerXbox360InputState { A = false, AxisLeftX = 100 };
        Assert.True(a.IsEqual(b));
        Assert.False(a.IsEqual(c));

        var d1 = new OutputControllerDualShock4InputState { Cross = true, DPad = DpadDirection.North };
        var d2 = new OutputControllerDualShock4InputState { Cross = true, DPad = DpadDirection.North };
        var d3 = new OutputControllerDualShock4InputState { Cross = true, HasMotion = true };
        Assert.True(d1.IsEqual(d2));
        Assert.False(d1.IsEqual(d3));
    }
}

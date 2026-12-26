using System;
using System.IO;
using BetterJoy.HIDApi;
using BetterJoy.Linux.Setup;
using Xunit;

namespace BetterJoy.Tests;

public sealed class LinuxSystemSetupTests
{
    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("   \n\t ", 0)]
    [InlineData("# legacy unversioned rule\nSUBSYSTEM==\"hidraw\", TAG+=\"uaccess\"\n", 1)]
    [InlineData("# BetterJoy2-Rules-Version: 2\nKERNEL==\"uhid\"\n", 2)]
    [InlineData("# betterjoy2-rules-version: 7\n", 7)]
    public void ParseRulesVersionFromText_ReturnsExpectedVersion(string? text, int expected)
    {
        Assert.Equal(expected, LinuxSystemSetup.ParseRulesVersionFromText(text));
    }

    [Fact]
    public void ReadInstalledRulesVersion_HandlesMissingLegacyAndCurrentFiles()
    {
        var tempDir = Directory.CreateTempSubdirectory("bj-rules-test-");
        try
        {
            var r70 = Path.Combine(tempDir.FullName, "70-betterjoy.rules");
            var r99 = Path.Combine(tempDir.FullName, "99-betterjoy-uinput.rules");

            // Missing both
            Assert.Equal(0, LinuxSystemSetup.ReadInstalledRulesVersion(r70, r99));

            // Only one exists
            File.WriteAllText(r70, "# BetterJoy2-Rules-Version: 2\n");
            Assert.Equal(0, LinuxSystemSetup.ReadInstalledRulesVersion(r70, r99));

            // One legacy (v1) + one v2 -> reports minimum (v1)
            File.WriteAllText(r99, "KERNEL==\"uinput\", MODE=\"0660\"\n");
            Assert.Equal(1, LinuxSystemSetup.ReadInstalledRulesVersion(r70, r99));

            // Both v2
            File.WriteAllText(r99, "# BetterJoy2-Rules-Version: 2\nKERNEL==\"uhid\", MODE=\"0660\"\n");
            Assert.Equal(2, LinuxSystemSetup.ReadInstalledRulesVersion(r70, r99));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("70-betterjoy.rules")]
    [InlineData("99-betterjoy-uinput.rules")]
    public void EmbeddedUdevRules_AreVersionedAndIncludeUhid(string fileName)
    {
        var content = LinuxSystemSetup.GetEmbeddedRuleContent(fileName);
        Assert.Equal(4, LinuxSystemSetup.CurrentUdevRulesVersion);
        Assert.Equal(LinuxSystemSetup.CurrentUdevRulesVersion, LinuxSystemSetup.ParseRulesVersionFromText(content));
        Assert.Contains("KERNEL==\"uhid\"", content, StringComparison.Ordinal);
        Assert.Contains("KERNEL==\"uinput\"", content, StringComparison.Ordinal);
        if (fileName == "70-betterjoy.rules")
        {
            Assert.Contains("KERNEL==\"input[0-9]*\"", content, StringComparison.Ordinal);
            Assert.Contains("ENV{ID_INPUT_JOYSTICK}=\"1\"", content, StringComparison.Ordinal);
            Assert.Contains("b110", content, StringComparison.Ordinal);
            Assert.Contains("conn_min_interval", content, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AreBleIntervalsOptimized_ParsesLeSectionAccurately()
    {
        var tempDir = Directory.CreateTempSubdirectory("bj-bt-test-");
        try
        {
            var conf = Path.Combine(tempDir.FullName, "main.conf");
            File.WriteAllText(conf, "[LE]\n#MinConnectionInterval=6\n#MaxConnectionInterval=12\n#ConnectionLatency=0\n");
            Assert.False(LinuxSystemSetup.AreBleIntervalsOptimized(conf));

            File.WriteAllText(conf, "[LE]\nMinConnectionInterval=6\nMaxConnectionInterval=12\nConnectionLatency=0\n");
            Assert.True(LinuxSystemSetup.AreBleIntervalsOptimized(conf));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void HidReadInterruptProbe_DoesNotThrow()
    {
        var ex = Record.Exception(() => _ = Device.IsReadInterruptSupported);
        Assert.Null(ex);
    }
}

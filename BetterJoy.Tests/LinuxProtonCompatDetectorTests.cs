using System;
using System.Text;
using System.Text.Json;
using BetterJoy.Linux;
using BetterJoy.Linux.Setup;
using Xunit;

namespace BetterJoy.Tests;

public class LinuxProtonCompatDetectorTests
{
    private static byte[] MakeEnviron(params string[] entries)
        => Encoding.UTF8.GetBytes(string.Join('\0', entries) + '\0');

    private static ControllerSnapshot MakeController(string mode, int padId = 0)
        => new(
            PadId: padId,
            Path: $"/dev/hidraw{padId}",
            SerialOrMac: $"00:11:22:33:44:0{padId}",
            Name: "Pro Controller 2",
            Type: "Pro2",
            Transport: "BLE",
            Battery: "Full",
            Charging: false,
            IsJoined: false,
            IsJoycon: false,
            IsLeft: false,
            IsPro2: true,
            HeadsetConnected: false,
            JoinedWith: null,
            State: "ATTACHED",
            EffectiveOutputMode: mode);

    [Fact]
    public void TryParseProtonConflict_DetectsWaylandAndInstallPathName()
    {
        var env = MakeEnviron(
            "HOME=/home/decim",
            "PROTON_ENABLE_WAYLAND=1",
            "PROTON_NO_STEAMINPUT=1",
            "STEAM_COMPAT_INSTALL_PATH=/mnt/storage-ssd/SteamLibrary/steamapps/common/Expedition 33",
            "SteamAppId=1903340");

        var detected = LinuxProtonCompatDetector.TryParseProtonConflict(env, out var gameName);

        Assert.True(detected);
        Assert.Equal("Expedition 33", gameName);
    }

    [Fact]
    public void TryParseProtonConflict_TrimsTrailingSlashOnInstallPath()
    {
        var env = MakeEnviron(
            "PROTON_USE_WAYLAND=1",
            "STEAM_COMPAT_INSTALL_PATH=/mnt/games/Cyberpunk 2077/");

        var detected = LinuxProtonCompatDetector.TryParseProtonConflict(env, out var gameName);

        Assert.True(detected);
        Assert.Equal("Cyberpunk 2077", gameName);
    }

    [Fact]
    public void TryParseProtonConflict_FallsBackToSteamAppId()
    {
        var env = MakeEnviron(
            "PROTON_NO_STEAMINPUT=1",
            "SteamAppId=1903340");

        var detected = LinuxProtonCompatDetector.TryParseProtonConflict(env, out var gameName);

        Assert.True(detected);
        Assert.Equal("App 1903340", gameName);
    }

    [Theory]
    [InlineData("PROTON_DISABLE_HIDRAW=1")]
    [InlineData("PROTON_PREFER_SDL=1")]
    [InlineData("PROTON_USE_SDL=1")]
    public void TryParseProtonConflict_IgnoresWhenSdlFallbackIsActive(string overrideVar)
    {
        var env = MakeEnviron(
            "PROTON_ENABLE_WAYLAND=1",
            "PROTON_NO_STEAMINPUT=1",
            overrideVar,
            "STEAM_COMPAT_INSTALL_PATH=/mnt/games/Expedition 33");

        var detected = LinuxProtonCompatDetector.TryParseProtonConflict(env, out _);

        Assert.False(detected);
    }

    [Fact]
    public void TryParseProtonConflict_IgnoresDisabledFlagsAndNonProton()
    {
        var disabledEnv = MakeEnviron(
            "PROTON_ENABLE_WAYLAND=0",
            "PROTON_NO_STEAMINPUT=false",
            "STEAM_COMPAT_INSTALL_PATH=/mnt/games/TestGame");

        var regularEnv = MakeEnviron(
            "HOME=/home/decim",
            "WAYLAND_DISPLAY=wayland-0",
            "PATH=/usr/bin:/bin");

        Assert.False(LinuxProtonCompatDetector.TryParseProtonConflict(disabledEnv, out _));
        Assert.False(LinuxProtonCompatDetector.TryParseProtonConflict(regularEnv, out _));
    }

    [Fact]
    public void IsLikelyProtonProcess_MatchesWineAndProtonArgs()
    {
        var wineGame = MakeEnviron("C:\\Games\\SandFall-Win64-Shipping.exe", "-dx12");
        var normalApp = MakeEnviron("/usr/bin/firefox", "--profile");

        Assert.True(LinuxProtonCompatDetector.IsLikelyProtonProcess(wineGame));
        Assert.False(LinuxProtonCompatDetector.IsLikelyProtonProcess(normalApp));
    }

    [Fact]
    public void GetAffectedHidModes_FiltersXbox360AndNone()
    {
        Assert.Null(LinuxProtonCompatDetector.GetAffectedHidModes([MakeController("xbox360"), MakeController("none", 1)]));

        var modes = LinuxProtonCompatDetector.GetAffectedHidModes([
            MakeController("xbox360", 0),
            MakeController("dualsense", 1),
            MakeController("ds4", 2),
            MakeController("dualsense", 3),
            MakeController("switchpro", 4)
        ]);

        Assert.Equal("dualsense,ds4,switchpro", modes);
    }

    [Fact]
    public void EngineStatusSnapshot_JsonRoundTripAndBackwardCompat()
    {
        var snapshot = new EngineStatusSnapshot(
            Version: "v9.0.0-rc.3",
            Running: true,
            MotionServerRunning: true,
            MotionServerEndpoint: "127.0.0.1:26760",
            BluetoothAdapterAvailable: true,
            BluetoothAdapterMac: "AA:BB:CC:DD:EE:FF",
            Controllers: [],
            ProtonCompatWarningGame: "Expedition 33",
            ProtonCompatWarningMode: "dualsense");

        var json = JsonSerializer.Serialize(snapshot);
        var roundTripped = JsonSerializer.Deserialize<EngineStatusSnapshot>(json);

        Assert.NotNull(roundTripped);
        Assert.Equal("Expedition 33", roundTripped.ProtonCompatWarningGame);
        Assert.Equal("dualsense", roundTripped.ProtonCompatWarningMode);

        // Older daemon JSON without the two new optional fields must deserialize cleanly.
        const string legacyJson = """
        {
          "Version": "v9.0.0-rc.3",
          "Running": true,
          "MotionServerRunning": false,
          "MotionServerEndpoint": "127.0.0.1:26760",
          "BluetoothAdapterAvailable": false,
          "BluetoothAdapterMac": null,
          "Controllers": []
        }
        """;

        var legacy = JsonSerializer.Deserialize<EngineStatusSnapshot>(legacyJson);
        Assert.NotNull(legacy);
        Assert.Null(legacy.ProtonCompatWarningGame);
        Assert.Null(legacy.ProtonCompatWarningMode);
    }
}

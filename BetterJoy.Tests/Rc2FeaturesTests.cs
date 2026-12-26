using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.App;
using BetterJoy.Config;
using BetterJoy.Controller;
using BetterJoy.Controller.Mapping;
using BetterJoy.Controller.Switch2;
using BetterJoy.Hardware.Data;
using BetterJoy.Hardware.SubCommand;
using BetterJoy.Linux;
using BetterJoy.Linux.Uhid;
using BetterJoy.Localization;
using BetterJoy.Platform;
using Xunit;

namespace BetterJoy.Tests;

[Collection("SettingsPath")]
public sealed class Rc2FeaturesTests
{
    [Theory]
    [InlineData(3260, true, BatteryLevel.Full)]
    [InlineData(3160, true, BatteryLevel.Medium)]
    [InlineData(3050, true, BatteryLevel.Low)]
    [InlineData(2900, true, BatteryLevel.Critical)]
    [InlineData(2750, true, BatteryLevel.Empty)]
    [InlineData(4100, false, BatteryLevel.Full)]
    [InlineData(3750, false, BatteryLevel.Medium)]
    [InlineData(3600, false, BatteryLevel.Low)]
    [InlineData(3450, false, BatteryLevel.Critical)]
    [InlineData(3300, false, BatteryLevel.Empty)]
    [InlineData(0, true, BatteryLevel.Unknown)]
    [InlineData(500, false, BatteryLevel.Unknown)]
    [InlineData(65535, false, BatteryLevel.Unknown)]
    public void DecodeBatteryLevel_HandlesJoycon2AndStandardRanges(ushort mv, bool isJoycon, BatteryLevel expected)
    {
        Assert.Equal(expected, Ns2Protocol.DecodeBatteryLevel(mv, isJoycon));
    }

    [Fact]
    public void IsChargingFromState_DetectsChargingAndUsb()
    {
        Assert.True(Ns2Protocol.IsChargingFromState(0x34, isUsb: false));
        Assert.False(Ns2Protocol.IsChargingFromState(0x00, isUsb: false));
        Assert.True(Ns2Protocol.IsChargingFromState(0x00, isUsb: true));
    }

    [Fact]
    public void ParseControllerColors_ParsesValidSpiTriplets()
    {
        byte[] spi = [0x22, 0x33, 0x44, 0xAA, 0xBB, 0xCC, 0x3F, 0xA9, 0xF5, 0x11, 0x22, 0x33];
        var (body, btn, accent) = Ns2Protocol.ParseControllerColors(spi, Joycon.ControllerType.Joycon2Left);
        Assert.Equal("#223344", body);
        Assert.Equal("#AABBCC", btn);
        Assert.Equal("#3FA9F5", accent);
    }

    [Fact]
    public void ParseControllerColors_IgnoresUnprogrammedAndFallsBack()
    {
        byte[] spi = [0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00];
        var (body, btn, accent) = Ns2Protocol.ParseControllerColors(spi, Joycon.ControllerType.Joycon2Right);
        var defaults = Ns2Protocol.GetDefaultColors(Joycon.ControllerType.Joycon2Right);
        Assert.Equal(defaults.BodyHex, body);
        Assert.Equal(defaults.ButtonHex, btn);
        Assert.Equal(defaults.AccentHex, accent);
    }

    [Fact]
    public void ControllerIconRenderer_RendersExpectedDimensionsAndColors()
    {
        var single = ControllerIconRenderer.RenderSingleRgba("Joycon2Left", "#2B2E33", "#1B1D21", "#3FA9F5", charging: true, 48, 48);
        Assert.Equal(48 * 48 * 4, single.Length);
        Assert.True(ContainsColorApprox(single, 0x3F, 0xA9, 0xF5, 25));

        var pair = ControllerIconRenderer.RenderJoinedPairRgba(
            "Joycon2Left", "#2B2E33", "#1B1D21", "#3FA9F5", false,
            "Joycon2Right", "#2B2E33", "#1B1D21", "#FF5E5B", false,
            56, 48);
        Assert.Equal(56 * 48 * 4, pair.Length);
        Assert.True(ContainsColorApprox(pair, 0x3F, 0xA9, 0xF5, 25));
        Assert.True(ContainsColorApprox(pair, 0xFF, 0x5E, 0x5B, 25));
    }

    [Fact]
    public void ControllerIconRenderer_Pro2AndPro1_RenderDistinctCrispSilhouettes()
    {
        var pro2 = ControllerIconRenderer.RenderSingleRgba("Pro2", "#232323", "#A0A0A0", "#E6E6E6", charging: false, 48, 48);
        var pro1 = ControllerIconRenderer.RenderSingleRgba("Pro", "#2D3138", "#E0E4EC", "#1B1D22", charging: false, 48, 48);

        Assert.Equal(48 * 48 * 4, pro2.Length);
        Assert.Equal(48 * 48 * 4, pro1.Length);

        // Transparent outer corners
        Assert.Equal(0, pro2[3]);
        Assert.Equal(0, pro2[(47 * 48 + 47) * 4 + 3]);
        Assert.Equal(0, pro1[3]);
        Assert.Equal(0, pro1[(47 * 48 + 47) * 4 + 3]);

        // Opaque center shell and lower ergonomic grip tips
        Assert.Equal(255, pro2[(20 * 48 + 24) * 4 + 3]);
        Assert.Equal(255, pro2[(33 * 48 + 9) * 4 + 3]);
        Assert.Equal(255, pro2[(33 * 48 + 38) * 4 + 3]);
        Assert.Equal(255, pro1[(20 * 48 + 24) * 4 + 3]);
        Assert.Equal(255, pro1[(33 * 48 + 9) * 4 + 3]);

        // Pro Controller 2 includes bright silver top bumper deck (> 0xC8)
        var hasSilverTopDeck = false;
        for (var y = 10; y <= 16; y++)
        {
            for (var x = 14; x <= 33; x++)
            {
                var i = (y * 48 + x) * 4;
                if (pro2[i + 3] > 200 && pro2[i] > 0xC8 && pro2[i + 1] > 0xC8 && pro2[i + 2] > 0xC8)
                {
                    hasSilverTopDeck = true;
                    break;
                }
            }
        }
        Assert.True(hasSilverTopDeck, "Expected Pro Controller 2 silver top bumper deck.");
    }

    [Fact]
    public void ControllerDisplayGroup_CollapsesJoinedPairIntoOnePlayer()
    {
        L.SetLanguage("en");
        var pro2 = new ControllerSnapshot(
            PadId: 0, Path: "ble://pro2", SerialOrMac: "aa", Name: "Pro Controller 2",
            Type: "Pro2", Transport: "BLE", Battery: "Medium", Charging: false,
            IsJoined: false, IsJoycon: false, IsLeft: false, IsPro2: true,
            HeadsetConnected: false, JoinedWith: null, State: "MotionDataOk",
            PlayerNumber: 1);

        var jcL = new ControllerSnapshot(
            PadId: 1, Path: "ble://jcl", SerialOrMac: "bb", Name: "Left Joy-Con 2",
            Type: "Joycon2Left", Transport: "BLE", Battery: "Full", Charging: false,
            IsJoined: true, IsJoycon: true, IsLeft: true, IsPro2: false,
            HeadsetConnected: false, JoinedWith: "ble://jcr", State: "MotionDataOk",
            PlayerNumber: 2);

        var jcR = new ControllerSnapshot(
            PadId: 2, Path: "ble://jcr", SerialOrMac: "cc", Name: "Right Joy-Con 2",
            Type: "Joycon2Right", Transport: "BLE", Battery: "Medium", Charging: false,
            IsJoined: true, IsJoycon: true, IsLeft: false, IsPro2: false,
            HeadsetConnected: false, JoinedWith: "ble://jcl", State: "MotionDataOk",
            PlayerNumber: 2);

        var third = new ControllerSnapshot(
            PadId: 3, Path: "ble://gc", SerialOrMac: "dd", Name: "NSO GameCube Controller",
            Type: "GameCubeNSO", Transport: "BLE", Battery: "Full", Charging: false,
            IsJoined: false, IsJoycon: false, IsLeft: false, IsPro2: false,
            HeadsetConnected: false, JoinedWith: null, State: "MotionDataOk",
            PlayerNumber: 3);

        var grouped = ControllerDisplayGroup.Group([jcR, third, pro2, jcL]);
        Assert.Equal(3, grouped.Count);
        Assert.Equal(1, grouped[0].PlayerNumber);
        Assert.False(grouped[0].IsPair);
        Assert.Equal(2, grouped[1].PlayerNumber);
        Assert.True(grouped[1].IsPair);
        Assert.Equal("Joy-Con 2 Pair", grouped[1].Title);
        Assert.Equal(jcL.Path, grouped[1].Primary.Path);
        Assert.Equal(jcR.Path, grouped[1].Secondary!.Path);
        Assert.Equal(3, grouped[2].PlayerNumber);
    }

    [Theory]
    [InlineData(3260, true, 100)]
    [InlineData(2800, true, 0)]
    [InlineData(3030, true, 50)]
    [InlineData(4150, false, 100)]
    [InlineData(3350, false, 0)]
    [InlineData(0, true, -1)]
    [InlineData(500, false, -1)]
    public void DecodeBatteryPercent_MapsExpectedPercentages(ushort mv, bool isJoycon, int expected)
    {
        var actual = Ns2Protocol.DecodeBatteryPercent(mv, isJoycon);
        if (expected < 0) Assert.True(actual < 0);
        else Assert.InRange(actual, expected - 2, expected + 2);
    }

    [Fact]
    public void Localization_All12LocalesHaveFullKeyParityAndNonEmptyValues()
    {
        var english = L.GetLocaleDictionary("en");
        Assert.True(english.Count >= 120);
        Assert.Equal(12, L.LocaleCodes.Count);

        foreach (var code in L.LocaleCodes)
        {
            var dict = L.GetLocaleDictionary(code);
            Assert.Equal(english.Count, dict.Count);
            foreach (var key in english.Keys)
            {
                Assert.True(dict.ContainsKey(key), $"Locale '{code}' missing key '{key}'");
                Assert.False(string.IsNullOrWhiteSpace(dict[key]), $"Locale '{code}' has blank value for '{key}'");
            }
        }
    }

    [Theory]
    [InlineData("es_ES.UTF-8", "es")]
    [InlineData("fr-FR", "fr")]
    [InlineData("de_DE.UTF-8@euro", "de")]
    [InlineData("ja_JP.UTF-8", "ja")]
    [InlineData("zh_CN.UTF-8", "zh")]
    [InlineData("ru_RU.UTF-8", "ru")]
    [InlineData("pt_BR.UTF-8", "pt")]
    [InlineData("gl_ES.UTF-8", "gl")]
    [InlineData("ca_ES.UTF-8", "ca")]
    [InlineData("eu_ES.UTF-8", "eu")]
    [InlineData("ast_ES.UTF-8", "ast")]
    [InlineData("en_US.UTF-8", "en")]
    [InlineData("zz_ZZ", "en")]
    public void Localization_ResolveLanguage_HandlesAllSupportedCodes(string raw, string expected)
    {
        Assert.Equal(expected, L.ResolveLanguage(raw));
    }

    [Fact]
    public void LinuxUhidBatteryDevice_BuildsClampedReportAndValidDescriptor()
    {
        Assert.Equal([0x01, 82, 0x02], LinuxUhidBatteryDevice.BuildBatteryReport(82, charging: false));
        Assert.Equal([0x01, 100, 0x01], LinuxUhidBatteryDevice.BuildBatteryReport(150, charging: true));
        Assert.Equal([0x01, 0, 0x02], LinuxUhidBatteryDevice.BuildBatteryReport(-10, charging: false));
        Assert.True(LinuxUhidBatteryDevice.BatteryReportDescriptor.Length > 20);
        // Starts with Consumer Control collection (0x05, 0x0C, 0x09, 0x01)
        Assert.Equal(0x05, LinuxUhidBatteryDevice.BatteryReportDescriptor[0]);
        Assert.Equal(0x0C, LinuxUhidBatteryDevice.BatteryReportDescriptor[1]);
        // Ends with End Collection (0xC0)
        Assert.Equal(0xC0, LinuxUhidBatteryDevice.BatteryReportDescriptor[^1]);
    }

    [Fact]
    public void GyroMouseFilter_AutoZeroesRestingBiasAndEliminatesDrift()
    {
        var filter = new GyroMouseFilter();
        var bias = new Vector3(0.21f, -0.56f, -0.85f);
        var flatAccel = new Vector3(0f, 0f, 1f);

        // Feed 40 resting samples (~0.6s) — should lock bias and emit 0 pixels throughout.
        var totalX = 0;
        var totalY = 0;
        for (var i = 0; i < 40; i++)
        {
            var (dx, dy) = filter.Process(bias, flatAccel, 0.016f, 1200f, 800f);
            totalX += dx;
            totalY += dy;
        }
        Assert.True(filter.IsBiasLocked);
        Assert.Equal(0, totalX);
        Assert.Equal(0, totalY);

        // Micro-noise below deadzone stays 0.
        var (nx, ny) = filter.Process(bias + new Vector3(0f, 0.4f, -0.35f), flatAccel, 0.016f, 1200f, 800f);
        Assert.Equal(0, nx);
        Assert.Equal(0, ny);

        // Real deliberate rotation moves smoothly in expected direction.
        var moveX = 0;
        var moveY = 0;
        for (var i = 0; i < 10; i++)
        {
            var (dx, dy) = filter.Process(bias + new Vector3(0f, -30f, 40f), flatAccel, 0.016f, 1200f, 800f);
            moveX += dx;
            moveY += dy;
        }
        Assert.True(moveX > 50, $"Expected positive X movement, got {moveX}");
        Assert.True(moveY > 30, $"Expected positive Y movement, got {moveY}");
    }

    [Fact]
    public void MouseMotionPacer_PreservesExactTotalAcrossSubstepsAndFastPassthrough()
    {
        // Fast USB-C (4 ms) and tuned BLE (10 ms <= 12.5 ms) -> emits 100% immediately in 1 step
        var fastTime = 0.0;
        var fastEmits = new List<(int X, int Y)>();
        using (var fast = new MouseMotionPacer((x, y) => { lock (fastEmits) fastEmits.Add((x, y)); }, startBackgroundThread: true, clockMs: () => fastTime))
        {
            // Warm EMA down from default 20 ms into tuned fast band (<= 12.5 ms)
            fast.Enqueue(1, 0);
            fastTime = 4.0;
            fast.Enqueue(1, 0);
            fastTime = 8.0;
            fast.Enqueue(1, 0);
            fastTime = 12.0;
            fast.Enqueue(1, 0);
            while (fast.FlushOneStep()) { }

            lock (fastEmits) { fastEmits.Clear(); }
            fastTime = 16.0;
            fast.Enqueue(5, -3);
            Assert.False(fast.FlushOneStep());
            fastTime = 26.0;
            fast.Enqueue(7, -2);
            Assert.False(fast.FlushOneStep());
            fastTime = 36.0;
            fast.Enqueue(9, -4);
            Assert.False(fast.FlushOneStep());
        }
        Assert.Equal([(5, -3), (7, -2), (9, -4)], fastEmits);

        // Coarse BLE cadence (~55 ms) -> emits >= 50% immediately at t=0, <= 2 background ticks (<= 8 ms tail), exact sum preserved
        var bleTime = 0.0;
        var bleEmits = new List<(int X, int Y)>();
        using (var ble = new MouseMotionPacer((x, y) => { lock (bleEmits) bleEmits.Add((x, y)); }, startBackgroundThread: true, clockMs: () => bleTime))
        {
            bleTime = 0.0;
            ble.Enqueue(10, 0);
            bleTime = 55.0;
            ble.Enqueue(10, 0);
            bleTime = 110.0;
            ble.Enqueue(10, 0);
            while (ble.FlushOneStep()) { }

            lock (bleEmits) { bleEmits.Clear(); }
            bleTime = 165.0;
            ble.Enqueue(24, -18);
            int leadX;
            lock (bleEmits)
            {
                Assert.NotEmpty(bleEmits);
                leadX = bleEmits[0].X;
            }
            Assert.True(leadX >= 12, $"Expected >= 50% immediate lead emission (12+ of 24), got {leadX}");

            var extraSteps = 0;
            while (ble.FlushOneStep())
            {
                extraSteps++;
            }
            Assert.InRange(extraSteps, 0, MouseMotionPacer.MaxPacingSteps - 1);
        }
        int sumX = 0, sumY = 0;
        lock (bleEmits)
        {
            foreach (var (x, y) in bleEmits) { sumX += x; sumY += y; }
        }
        Assert.Equal(24, sumX);
        Assert.Equal(-18, sumY);
    }

    [Fact]
    public void ControllerPrefsStore_RoundTripsAndClearsOverrides()
    {
        var origPath = Settings.SettingsPath;
        var tempDir = Directory.CreateTempSubdirectory("bj-prefs-test-");
        try
        {
            Settings.SettingsPath = Path.Combine(tempDir.FullName, "settings");
            const string mac = "98:E2:55:9F:AA:BB";

            ControllerPrefsStore.SetGyroMode(mac, "mouse");
            ControllerPrefsStore.SetOpticalMouse(mac, false);
            Assert.Equal("mouse", ControllerPrefsStore.GetGyroMode(mac));
            Assert.Equal(false, ControllerPrefsStore.GetOpticalMouse(mac));

            ControllerPrefsStore.SetGyroMode(mac, "default");
            ControllerPrefsStore.SetOpticalMouse(mac, null);
            Assert.Null(ControllerPrefsStore.GetGyroMode(mac));
            Assert.Null(ControllerPrefsStore.GetOpticalMouse(mac));
        }
        finally
        {
            Settings.SettingsPath = origPath;
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Switch2Device_Detach_DisconnectsActiveVirtualControllers()
    {
        var origFactory = RuntimeContext.GamepadFactory;
        var fakeXbox = new TrackingXbox360();
        try
        {
            RuntimeContext.GamepadFactory = new TrackingGamepadFactory(fakeXbox);
            using var transport = new StubSwitch2Transport();
            var device = new Switch2Device(
                logger: null,
                form: new NullUiHost(),
                transport: transport,
                path: "ble://78818c1e03f3",
                serial: "78818c1e03f3",
                isUsb: false,
                padId: 0,
                type: Joycon.ControllerType.Pro2);

            device.ConnectViGEm();
            Assert.True(device.OutXbox.IsConnected());

            device.Detach();

            Assert.False(device.OutXbox.IsConnected());
            Assert.True(fakeXbox.DisconnectCount >= 1);
            Assert.True(transport.Stopped);
            Assert.True(transport.Disposed);
        }
        finally
        {
            RuntimeContext.GamepadFactory = origFactory;
        }
    }

    private sealed class TrackingXbox360 : IOutputControllerXbox360
    {
        private bool _connected;
        public int DisconnectCount { get; private set; }
        public event Action<RumbleFeedbackEventArgs>? FeedbackReceived { add { } remove { } }
        public bool IsConnected() => _connected;
        public void Connect() => _connected = true;
        public void Disconnect()
        {
            DisconnectCount++;
            _connected = false;
        }
        public bool UpdateInput(OutputControllerXbox360InputState newState) => _connected;
    }

    private sealed class TrackingGamepadFactory(TrackingXbox360 xbox) : IVirtualGamepadFactory
    {
        public IOutputControllerXbox360 CreateXbox360(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null) => xbox;
        public IOutputControllerDualShock4 CreateDualShock4(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null) => new NullOutputControllerDualShock4();
    }

    private sealed class NullUiHost : IControllerUiHost
    {
        public bool AllowCalibration => false;
        public short[]? ActiveCalibrationMotionData(string serNum) => null;
        public ushort[]? ActiveCaliSticksData(string serNum) => null;
        public void AddController(IControllerDevice controller) { }
        public void RemoveController(IControllerDevice controller) { }
        public void JoinJoycon(IControllerDevice controller, IControllerDevice other) { }
        public void SplitJoycon(IControllerDevice controller, IControllerDevice other) { }
        public void SetBatteryColor(IControllerDevice controller, BatteryLevel batteryLevel) { }
        public void SetCharging(IControllerDevice controller, bool charging) { }
        public void Tooltip(string msg) { }
    }

    private sealed class StubSwitch2Transport : ISwitch2Transport
    {
        public bool Stopped { get; private set; }
        public bool Disposed { get; private set; }
        public event EventHandler<byte[]>? InputReportReceived { add { } remove { } }
        public event EventHandler? LinkDropped { add { } remove { } }
        public event EventHandler<bool>? HeadsetStateChanged { add { } remove { } }
        public bool IsUsb => false;
        public bool SupportsBleAudio => false;
        public bool HasHeadsetJackDetect => true;
        public bool IsHeadsetConnected => false;
        public ushort ProductId => Ns2Protocol.PidPro2;
        public byte[] Mac { get; } = [0x78, 0x81, 0x8C, 0x1E, 0x03, 0xF3];
        public Task ConnectAsync(CancellationToken ct) => Task.CompletedTask;
        public Task PairHostAsync(byte[] hostMac, CancellationToken ct) => Task.CompletedTask;
        public Task<byte[]> SendCommandAsync(byte command, byte subcommand, ReadOnlyMemory<byte> data, CancellationToken ct) => Task.FromResult(Array.Empty<byte>());
        public Task<byte[]> ReadMemoryAsync(int length, uint address, CancellationToken ct) => Task.FromResult(new byte[length]);
        public void SetRumble(bool on) { }
        public Task SetPlayerLedAsync(int padId, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> WriteBleAudioCommandAsync(byte[] payload, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> WriteBleAudioOutputAsync(byte[] payload, CancellationToken ct) => Task.FromResult(false);
        public Task ReinitializeUsbAudioAsync(CancellationToken ct) => Task.CompletedTask;
        public Task StopAsync()
        {
            Stopped = true;
            return Task.CompletedTask;
        }
        public void Dispose() => Disposed = true;
    }

    private static bool ContainsColorApprox(byte[] rgba, byte r, byte g, byte b, int tol)
    {
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            if (rgba[i + 3] < 200) continue;
            if (System.Math.Abs(rgba[i] - r) <= tol &&
                System.Math.Abs(rgba[i + 1] - g) <= tol &&
                System.Math.Abs(rgba[i + 2] - b) <= tol)
            {
                return true;
            }
        }
        return false;
    }
}

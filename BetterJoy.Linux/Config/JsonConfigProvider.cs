using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using BetterJoy.Platform;

namespace BetterJoy.Linux.Config;

/// <summary>
/// XDG-compliant JSON configuration provider (~/.config/betterjoy/config.json).
/// </summary>
public sealed class JsonConfigProvider : IConfigProvider
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, string> _values;

    public string FilePath => _path;

    public static string DefaultConfigDirectory =>
        Path.Combine(
            Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
            "betterjoy");

    public static Dictionary<string, string> CreateDefaults() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["IP"] = "127.0.0.1",
        ["Port"] = "26760",
        ["MotionServer"] = "true",
        ["AutoDiscoverSwitch2Ble"] = "true",
        ["LowFreqRumble"] = "160",
        ["HighFreqRumble"] = "320",
        ["EnableRumble"] = "true",
        ["EnableShakeInput"] = "false",
        ["ShakeInputSensitivity"] = "10",
        ["ShakeInputDelay"] = "200",
        ["SwapAB"] = "false",
        ["SwapXY"] = "false",
        ["AllowCalibration"] = "true",
        ["StickLeftDeadzone"] = "0.15",
        ["StickRightDeadzone"] = "0.15",
        ["StickLeftRange"] = "0.90",
        ["StickRightRange"] = "0.90",
        ["StickLeftAntiDeadzone"] = "0.0",
        ["StickRightAntiDeadzone"] = "0.0",
        ["SticksShape"] = "circle",
        ["GyroAnalogSliders"] = "false",
        ["GyroAnalogSensitivity"] = "400",
        ["UseHidHide"] = "true",
        ["HIDHideAlwaysOn"] = "false",
        ["PurgeAffectedDevices"] = "false",
        ["PurgeWhitelist"] = "false",
        ["HomeLEDOn"] = "true",
        ["GyroToJoyOrMouse"] = "none",
        ["GyroTarget"] = "p1",
        ["EnableJoycon2OpticalMouse"] = "true",
        ["UseFilteredIMU"] = "true",
        ["AHRS_beta"] = "0.05",
        ["GyroMouseSensitivity"] = "1200,800",
        ["GyroStickSensitivity"] = "40.0,10.0",
        ["GyroStickReduction"] = "1.5",
        ["GyroHoldToggle"] = "true",
        ["GyroLeftHanded"] = "false",
        ["DragToggle"] = "false",
        ["ShowAsXInput"] = "true",
        ["ShowAsDS4"] = "false",
        ["OutputMode"] = "xbox360",
        ["EnablePro2Audio"] = "true",
        ["Pro2AudioMirror"] = "true",
        ["EnablePro2UsbMic"] = "true",
        ["AutoSwitchPro2UsbMic"] = "false",
        ["AutoPowerOff"] = "false",
        ["PowerOffInactivity"] = "-1",
        ["HomeLongPowerOff"] = "true",
        ["ChangeOrientationDoubleClick"] = "true",
        ["DoNotRejoinJoycons"] = "none",
        ["CloseBehavior"] = "ask",
        ["Language"] = "auto",
        ["DebugType"] = "none"
    };

    public JsonConfigProvider(string? path = null)
    {
        _path = path ?? Path.Combine(DefaultConfigDirectory, "config.json");
        _values = CreateDefaults();
        Load();
    }

    public string? GetValue(string key)
    {
        lock (_lock)
        {
            return _values.TryGetValue(key, out var val) ? val : null;
        }
    }

    public void SetValue(string key, string value)
    {
        lock (_lock)
        {
            _values[key] = value;
            SaveUnsafe();
        }
    }

    public IReadOnlyDictionary<string, string> GetAll()
    {
        lock (_lock)
        {
            return new Dictionary<string, string>(_values, StringComparer.OrdinalIgnoreCase);
        }
    }

    private void Load()
    {
        lock (_lock)
        {
            if (!File.Exists(_path))
            {
                SaveUnsafe();
                return;
            }

            try
            {
                var json = File.ReadAllText(_path);
                var parsed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
                if (parsed == null) return;

                foreach (var (k, v) in parsed)
                {
                    _values[k] = v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString();
                }
            }
            catch
            {
                // Keep defaults on malformed JSON
            }
        }
    }

    private void SaveUnsafe()
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(_path, JsonSerializer.Serialize(_values, JsonOpts));
    }
}

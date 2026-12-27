using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.Controller.Mapping;
using BetterJoy.Linux.Config;
using BetterJoy.Linux.Ipc;
using BetterJoy.Linux.Setup;
using BetterJoy.Linux.Switch2.Ble;
using BetterJoy.Linux.Uhid;
using BetterJoy.Linux.UInput;

namespace BetterJoy.Linux;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "run";

        return cmd switch
        {
            "run" or "daemon" => await RunDaemonAsync(),
            "quit" or "stop" => await QuitAsync(),
            "status" => await StatusAsync(args.Skip(1).ToArray()),
            "pair" => await PairAsync(args.Skip(1).ToArray()),
            "join" or "split" => await SimpleActionAsync(cmd, args.Skip(1).ToArray()),
            "locate" => await SimpleActionAsync("locate", args.Skip(1).ToArray()),
            "disconnect" => await SimpleActionAsync("disconnect", args.Skip(1).ToArray()),
            "config" => await ConfigAsync(args.Skip(1).ToArray()),
            "mode" => await ModeAsync(args.Skip(1).ToArray()),
            "setup-udev" or "update-rules" => await SetupUdevAsync(),
            "doctor" => RunDoctor(),
            "--selftest-uinput" => RunUinputSelfTest(),
            "--selftest-battery" => RunBatterySelfTest(),
            "-h" or "--help" or "help" => PrintHelp(),
            _ => PrintUnknown(cmd)
        };
    }

    private static async Task<int> RunDaemonAsync()
    {
        using var engine = new BetterJoyLinuxEngine();
        using var stopCts = new CancellationTokenSource();
        using var ipc = new LinuxDaemonIpcServer(
            engine,
            onShutdownRequested: () =>
            {
                try { stopCts.Cancel(); } catch (ObjectDisposedException) { }
            });

        engine.LogEmitted += line =>
            Console.WriteLine($"{line.Timestamp:HH:mm:ss} [{line.Level.ToUpperInvariant(),-7}] {line.Message}");

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stopCts.Cancel();
        };

        using var sigtermReg = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
        {
            ctx.Cancel = true;
            stopCts.Cancel();
        });

        EventHandler onProcessExit = (_, _) =>
        {
            try { stopCts.Cancel(); } catch (ObjectDisposedException) { }
        };
        AppDomain.CurrentDomain.ProcessExit += onProcessExit;

        engine.Start();
        ipc.Start();
        Console.WriteLine($"IPC socket listening at {ipc.SocketPath}");

        try
        {
            await Task.Delay(Timeout.Infinite, stopCts.Token);
        }
        catch (OperationCanceledException) { }

        AppDomain.CurrentDomain.ProcessExit -= onProcessExit;
        await engine.StopAsync();
        return 0;
    }

    private static async Task<int> QuitAsync()
    {
        var client = new LinuxDaemonIpcClient();
        if (!client.IsDaemonAvailable())
        {
            Console.Error.WriteLine("BetterJoy daemon is not running.");
            return 1;
        }

        try
        {
            var resp = await client.CallAsync(new IpcRequest("shutdown"));
            if (!resp.Ok)
            {
                Console.Error.WriteLine($"Failed to stop BetterJoy: {resp.Error}");
                return 1;
            }
            Console.WriteLine("BetterJoy shutdown requested.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to stop BetterJoy: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> StatusAsync(string[] args)
    {
        var jsonMode = args.Contains("--json");
        var client = new LinuxDaemonIpcClient();
        var status = await client.TryGetStatusAsync();
        if (status == null)
        {
            Console.Error.WriteLine("BetterJoy daemon is not running. Start it with: betterjoy run");
            return 1;
        }

        if (jsonMode)
        {
            Console.WriteLine(JsonSerializer.Serialize(status, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        Console.WriteLine($"BetterJoy2 Linux {status.Version}");
        Console.WriteLine($"  DSU Server : {(status.MotionServerRunning ? $"RUNNING ({status.MotionServerEndpoint})" : "OFF")}");
        Console.WriteLine($"  Bluetooth  : {(status.BluetoothAdapterAvailable ? $"OK ({status.BluetoothAdapterMac})" : "No adapter detected")}");
        Console.WriteLine($"  Controllers: {status.Controllers.Count}");
        foreach (var c in status.Controllers)
        {
            var modeLabel = c.OutputModeOverride != null ? $"{c.EffectiveOutputMode} (override)" : c.EffectiveOutputMode;
            var flags = $"{c.Transport}, {c.Battery}{(c.Charging ? "+" : "")}, mode={modeLabel}{(c.IsJoined ? ", joined" : "")}{(c.HeadsetConnected ? ", headset" : "")}";
            Console.WriteLine($"    [P{c.PadId + 1}] {c.Name} ({flags}) — {c.SerialOrMac}");
        }
        return 0;
    }

    private static async Task<int> PairAsync(string[] args)
    {
        var timeoutSec = 15;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--timeout" && int.TryParse(args[i + 1], out var parsed))
            {
                timeoutSec = Math.Clamp(parsed, 3, 120);
            }
        }

        var client = new LinuxDaemonIpcClient();
        if (!client.IsDaemonAvailable())
        {
            Console.Error.WriteLine("BetterJoy daemon is not running. Start it with: betterjoy run");
            return 1;
        }

        Console.WriteLine($"Scanning for Switch 2 controllers in pairing mode (hold SYNC) for {timeoutSec}s...");
        var resp = await client.CallAsync(new IpcRequest("pair", TimeoutSec: timeoutSec));
        if (!resp.Ok)
        {
            Console.Error.WriteLine($"Pairing failed: {resp.Error}");
            return 1;
        }

        var paired = resp.Data?.GetProperty("paired").GetString();
        if (string.IsNullOrEmpty(paired))
        {
            Console.WriteLine("No Switch 2 controller paired within timeout.");
            return 2;
        }

        Console.WriteLine($"Paired: {paired}");
        return 0;
    }

    private static async Task<int> SimpleActionAsync(string method, string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine($"Usage: betterjoy {method} <pad-number|serial|path>");
            return 1;
        }

        var client = new LinuxDaemonIpcClient();
        if (!client.IsDaemonAvailable())
        {
            Console.Error.WriteLine("BetterJoy daemon is not running.");
            return 1;
        }

        var resp = await client.CallAsync(new IpcRequest(method, Arg1: args[0]));
        if (!resp.Ok)
        {
            Console.Error.WriteLine(resp.Error);
            return 1;
        }
        Console.WriteLine($"{method}: ok ({resp.Data})");
        return 0;
    }

    private static async Task<int> ConfigAsync(string[] args)
    {
        var provider = new JsonConfigProvider();
        if (args.Length == 0 || args[0] == "list")
        {
            Console.WriteLine($"# {provider.FilePath}");
            foreach (var (k, v) in provider.GetAll().OrderBy(p => p.Key))
            {
                Console.WriteLine($"{k} = {v}");
            }
            return 0;
        }

        if (args[0] == "get" && args.Length >= 2)
        {
            Console.WriteLine(provider.GetValue(args[1]) ?? "");
            return 0;
        }

        if (args[0] == "set" && args.Length >= 3)
        {
            var client = new LinuxDaemonIpcClient();
            if (client.IsDaemonAvailable())
            {
                var resp = await client.CallAsync(new IpcRequest("config.set", args[1], args[2]));
                if (!resp.Ok)
                {
                    Console.Error.WriteLine(resp.Error);
                    return 1;
                }
            }
            else
            {
                provider.SetValue(args[1], args[2]);
            }
            Console.WriteLine($"{args[1]} = {args[2]}");
            return 0;
        }

        Console.Error.WriteLine("Usage: betterjoy config [list | get <key> | set <key> <value>]");
        return 1;
    }

    private static async Task<int> ModeAsync(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: betterjoy mode <global|pad-number|serial|path> <default|xbox360|ds4|dualsense|switchpro|none>");
            return 1;
        }

        var target = args[0];
        var modeRaw = args[1];
        var client = new LinuxDaemonIpcClient();

        if (string.Equals(target, "global", StringComparison.OrdinalIgnoreCase))
        {
            if (!ControllerOutputModeExtensions.TryParse(modeRaw, out var parsed))
            {
                Console.Error.WriteLine($"Unknown mode '{modeRaw}'. Valid values: xbox360, ds4, dualsense, switchpro, none.");
                return 1;
            }

            if (client.IsDaemonAvailable())
            {
                var resp = await client.CallAsync(new IpcRequest("config.set", "OutputMode", parsed.ToConfigString()));
                if (!resp.Ok)
                {
                    Console.Error.WriteLine(resp.Error);
                    return 1;
                }
            }
            else
            {
                var provider = new JsonConfigProvider();
                provider.SetValue("OutputMode", parsed.ToConfigString());
                provider.SetValue("ShowAsXInput", parsed == ControllerOutputMode.Xbox360 ? "true" : "false");
                provider.SetValue("ShowAsDS4", parsed == ControllerOutputMode.DualShock4 ? "true" : "false");
            }

            Console.WriteLine($"Global output mode set to {parsed.ToDisplayName()}.");
            return 0;
        }

        if (!client.IsDaemonAvailable())
        {
            Console.Error.WriteLine("BetterJoy daemon is not running.");
            return 1;
        }

        var modeResp = await client.CallAsync(new IpcRequest("controller.mode", target, modeRaw));
        if (!modeResp.Ok)
        {
            Console.Error.WriteLine(modeResp.Error);
            return 1;
        }

        Console.WriteLine($"mode ({target}): {modeRaw}");
        return 0;
    }

    private static async Task<int> SetupUdevAsync()
    {
        var current = LinuxSystemSetup.CheckStatus();
        if (current.IsUpToDate)
        {
            Console.WriteLine(current.Summary);
            return 0;
        }

        Console.WriteLine($"Current status: {current.Summary}");
        Console.WriteLine($"Installing/upgrading BetterJoy2 udev rules to v{LinuxSystemSetup.CurrentUdevRulesVersion}...");
        var result = await LinuxSystemSetup.UpgradeSystemRulesAsync();
        if (result.Ok)
        {
            Console.WriteLine(result.Message);
            var client = new LinuxDaemonIpcClient();
            if (client.IsDaemonAvailable())
            {
                try
                {
                    var resp = await client.CallAsync(new IpcRequest("system.reload_rules"));
                    if (resp.Ok)
                    {
                        Console.WriteLine("Reloaded virtual controllers on running betterjoy daemon.");
                    }
                }
                catch { }
            }
            return 0;
        }

        Console.Error.WriteLine(result.Message);
        return 1;
    }

    private static int RunDoctor()
    {
        Console.WriteLine($"BetterJoy2 Linux Doctor ({BetterJoyLinuxEngine.VersionString})");
        Console.WriteLine("================================================");
        var issues = 0;
        var rulesStatus = LinuxSystemSetup.CheckStatus();

        // 1. /dev/uinput
        if (rulesStatus.UinputAccessible)
        {
            PrintCheck("OK", "/dev/uinput", "read/write access granted");
        }
        else
        {
            PrintCheck("FAIL", "/dev/uinput", "cannot open RW — run 'betterjoy setup-udev' or click 'Update System Rules'");
            issues++;
        }

        // 1b. /dev/uhid (native kernel HID for Switch Pro, DualSense & DS4 with Gyro & HD Rumble)
        if (rulesStatus.UhidAccessible)
        {
            PrintCheck("OK", "/dev/uhid", "read/write available (native Switch Pro / DualSense / DS4 HID + Gyro + HD Rumble)");
        }
        else
        {
            PrintCheck("WARN", "/dev/uhid", "unavailable — run 'betterjoy setup-udev' to enable native HID Gyro & HD Rumble");
        }

        // 2. Native shared libraries
        CheckLib("libhidapi-hidraw.so.0", "hidapi (Switch 1/2 HID)", ref issues);
        CheckLib("libusb-1.0.so.0", "libusb (Switch 2 USB-C bulk)", ref issues);
        CheckLib("libpulse-simple.so.0", "PipeWire/PulseAudio (Pro 2 audio)", ref issues);
        CheckLib("libopus.so.0", "libopus (optional system opus; Concentus built-in)", ref issues, required: false);

        // 3. pactl CLI
        var pactlOk = CheckCommand("pactl");
        PrintCheck(pactlOk ? "OK" : "WARN", "pactl CLI", pactlOk ? "available (PipeWire USB audio/mic switching)" : "not found");

        // 4. udev rules version
        if (rulesStatus.InstalledRulesVersion >= rulesStatus.RequiredRulesVersion)
        {
            PrintCheck("OK", "udev rules", $"v{rulesStatus.InstalledRulesVersion} (up to date)");
        }
        else if (rulesStatus.InstalledRulesVersion == 0)
        {
            PrintCheck("WARN", "udev rules", $"missing (required v{rulesStatus.RequiredRulesVersion}) — run 'betterjoy setup-udev'");
        }
        else
        {
            PrintCheck("WARN", "udev rules", $"v{rulesStatus.InstalledRulesVersion} -> v{rulesStatus.RequiredRulesVersion} update needed — run 'betterjoy setup-udev'");
        }

        // 5. Bluetooth adapter
        var hasBt = LinuxBleScanner.HasSystemBluetoothAdapter();
        PrintCheck(hasBt ? "OK" : "WARN", "Bluetooth adapter", hasBt ? "hci adapter present (Switch 2 BLE ready)" : "none detected in /sys/class/bluetooth (USB-C still works)");

        // 6. joycond conflict check
        var joycondActive = CheckSystemdActive("joycond.service");
        PrintCheck(joycondActive ? "WARN" : "OK", "joycond conflict", joycondActive ? "joycond.service is ACTIVE — stop it to avoid double input" : "not active");

        // 7. DSU port 26760
        try
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 26760));
            PrintCheck("OK", "DSU port 26760", "available (127.0.0.1:26760)");
        }
        catch (SocketException)
        {
            var daemonUp = new LinuxDaemonIpcClient().IsDaemonAvailable();
            PrintCheck(daemonUp ? "OK" : "WARN", "DSU port 26760", daemonUp ? "in use by running betterjoy daemon" : "in use by another process");
        }

        Console.WriteLine();
        Console.WriteLine(issues == 0 ? "All required checks passed." : $"{issues} required check(s) failed.");
        return issues == 0 ? 0 : 1;
    }

    private static int RunUinputSelfTest()
    {
        Console.WriteLine("Running live /dev/uinput smoke test...");
        using var xbox = new LinuxUinputXbox360(name: "BetterJoy2 Smoke Test Xbox360", mac: "test:01");
        using var ds4 = new LinuxUinputDualShock4(name: "BetterJoy2 Smoke Test DS4", mac: "test:02");
        using var injector = new LinuxUinputInjector();

        xbox.Connect();
        ds4.Connect();
        injector.MoveMouseBy(0, 0);
        injector.KeyClick(0); // ensure device creation path exercised cleanly

        Thread.Sleep(250);
        var procDevices = File.ReadAllText("/proc/bus/input/devices");
        var xboxOk = procDevices.Contains("BetterJoy2 Smoke Test Xbox360", StringComparison.Ordinal);
        var ds4Ok = procDevices.Contains("BetterJoy2 Smoke Test DS4", StringComparison.Ordinal);

        var xState = new OutputControllerXbox360InputState { A = true, AxisLeftY = short.MinValue, TriggerRight = 255 };
        var dState = new OutputControllerDualShock4InputState { Cross = true, ThumbLeftX = 200, DPad = DpadDirection.North };
        var xEmitted = xbox.UpdateInput(xState);
        var dEmitted = ds4.UpdateInput(dState);

        Console.WriteLine($"Xbox360 present={xboxOk} emitted={xEmitted}");
        Console.WriteLine($"DS4     present={ds4Ok} emitted={dEmitted}");

        xbox.Disconnect();
        ds4.Disconnect();

        return xboxOk && ds4Ok && xEmitted && dEmitted ? 0 : 1;
    }

    private static int RunBatterySelfTest()
    {
        Console.WriteLine("Running live /dev/uhid UPower battery smoke test...");
        using var bat = new LinuxUhidBatteryDevice("BetterJoy2 Battery Test", isUsb: false, mac: "98:b6:e9:be:ef:01");
        bat.Connect();
        _ = bat.UpdateBattery(82, charging: false);
        Thread.Sleep(1500);

        var psDir = "/sys/class/power_supply";
        var found = false;
        if (Directory.Exists(psDir))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(psDir))
            {
                var name = Path.GetFileName(entry);
                var modelPath = Path.Combine(entry, "model_name");
                var capPath = Path.Combine(entry, "capacity");
                var model = File.Exists(modelPath) ? File.ReadAllText(modelPath).Trim() : "";
                var cap = File.Exists(capPath) ? File.ReadAllText(capPath).Trim() : "";
                if (model.Contains("BetterJoy2", StringComparison.OrdinalIgnoreCase) || name.Contains("b110", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"power_supply found: {name} model='{model}' capacity={cap}%");
                    found = true;
                }
            }
        }

        Console.WriteLine($"UPower test result: found={found}");
        bat.Disconnect();
        return found ? 0 : 1;
    }

    private static void CheckLib(string soName, string label, ref int issues, bool required = true)
    {
        if (NativeLibrary.TryLoad(soName, out var handle))
        {
            NativeLibrary.Free(handle);
            PrintCheck("OK", soName, label);
        }
        else
        {
            PrintCheck(required ? "FAIL" : "WARN", soName, $"missing ({label})");
            if (required) issues++;
        }
    }

    private static bool CheckCommand(string name)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        return pathEnv.Split(':').Any(dir => File.Exists(Path.Combine(dir, name)));
    }

    private static bool CheckSystemdActive(string unit)
    {
        try
        {
            var psi = new ProcessStartInfo("systemctl")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            psi.ArgumentList.Add("is-active");
            psi.ArgumentList.Add("--quiet");
            psi.ArgumentList.Add(unit);
            using var p = Process.Start(psi);
            p?.WaitForExit(1500);
            return p?.ExitCode == 0;
        }
        catch { return false; }
    }

    private static void PrintCheck(string status, string name, string detail)
        => Console.WriteLine($"  [{status,-4}] {name,-24} {detail}");

    private static int PrintUnknown(string cmd)
    {
        Console.Error.WriteLine($"Unknown command: {cmd}");
        _ = PrintHelp();
        return 1;
    }

    private static int PrintHelp()
    {
        Console.WriteLine("""
            BetterJoy2 Linux CLI — Switch 1 & Switch 2 Controller Bridge

            Usage: betterjoy <command> [options]

            Commands:
              run                         Start daemon (DSU :26760 + HID/USB + BLE + IPC)
              quit                        Stop the running BetterJoy2 daemon or GUI
              status [--json]             Show connected controllers and status
              pair [--timeout N]          Pair a Switch 2 controller in sync mode (BLE)
              join <id|serial>            Join/split Joy-Con pair
              split <id|serial>           Split Joy-Con pair
              locate <id|serial>          Vibrate controller to locate it
              disconnect <id|serial>      Disconnect controller
              config [list|get|set k v]   Read or update ~/.config/betterjoy/config.json
              mode <global|id> <mode>     Set output mode (xbox360|switchpro|dualsense|ds4|none|default)
              setup-udev                  Install/upgrade udev rules and load uinput/uhid modules
              doctor                      Check uinput, uhid, libraries, udev, BT, DSU port
            """);
        return 0;
    }
}

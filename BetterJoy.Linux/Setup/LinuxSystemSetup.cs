using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.Linux.Uhid;
using BetterJoy.Linux.UInput;

namespace BetterJoy.Linux.Setup;

public enum DiagnosticSeverity
{
    Ok,
    Info,
    Warning,
    Error
}

public sealed record DiagnosticCheckItem(
    string Id,
    string Title,
    string Detail,
    DiagnosticSeverity Severity,
    string? FixActionId = null,
    string? FixLabel = null);

public sealed record SystemRulesStatus(
    bool IsUpToDate,
    int InstalledRulesVersion,
    int RequiredRulesVersion,
    bool UinputAccessible,
    bool UhidAccessible,
    string Summary);

public sealed record SystemRulesUpgradeResult(
    bool Ok,
    string Message,
    SystemRulesStatus Status);

public static class LinuxSystemSetup
{
    public const int CurrentUdevRulesVersion = 4;
    public const string DefaultRules70Path = "/etc/udev/rules.d/70-betterjoy.rules";
    public const string DefaultRules99Path = "/etc/udev/rules.d/99-betterjoy-uinput.rules";
    public const string DefaultBluetoothConfPath = "/etc/bluetooth/main.conf";

    private const string VersionPrefix = "# BetterJoy2-Rules-Version:";

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEuid();

    public static int ParseRulesVersionFromText(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return 0;
        }

        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith(VersionPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var value = trimmed[VersionPrefix.Length..].Trim();
                if (int.TryParse(value, out var parsed) && parsed > 0)
                {
                    return parsed;
                }
            }
        }

        // Legacy unversioned BetterJoy2 rules file.
        return 1;
    }

    public static int ReadInstalledRulesVersion(
        string rules70Path = DefaultRules70Path,
        string rules99Path = DefaultRules99Path)
    {
        if (!File.Exists(rules70Path) || !File.Exists(rules99Path))
        {
            return 0;
        }

        try
        {
            var c70 = File.ReadAllText(rules70Path);
            var c99 = File.ReadAllText(rules99Path);
            return Math.Min(ParseRulesVersionFromText(c70), ParseRulesVersionFromText(c99));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    public static string GetEmbeddedRuleContent(string fileName)
    {
        var resourceName = "BetterJoy.Linux.udev." + fileName;
        using var stream = typeof(LinuxSystemSetup).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded udev rule resource '{resourceName}' not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static bool CanOpenUinput()
    {
        var fd = LinuxUinputNative.Open("/dev/uinput", LinuxUinputNative.O_RDWR | LinuxUinputNative.O_NONBLOCK);
        if (fd >= 0)
        {
            _ = LinuxUinputNative.Close(fd);
            return true;
        }

        return false;
    }

    public static System.Collections.Generic.IReadOnlyList<DiagnosticCheckItem> RunDiagnostics(EngineStatusSnapshot? status = null)
    {
        var items = new System.Collections.Generic.List<DiagnosticCheckItem>();
        var rules = CheckStatus();

        items.Add(rules.UinputAccessible
            ? new DiagnosticCheckItem("uinput", "/dev/uinput (Virtual Gamepad)", "Read/write access OK — Xbox 360 and fallback controllers ready.", DiagnosticSeverity.Ok)
            : new DiagnosticCheckItem("uinput", "/dev/uinput (Virtual Gamepad)", "Permission denied or unavailable — virtual controllers cannot be created.", DiagnosticSeverity.Error, "update_rules", "Update System Rules"));

        items.Add(rules.UhidAccessible
            ? new DiagnosticCheckItem("uhid", "/dev/uhid (Native HID)", "Read/write access OK — DualSense, DS4, Switch Pro Gyro & HD Rumble enabled.", DiagnosticSeverity.Ok)
            : new DiagnosticCheckItem("uhid", "/dev/uhid (Native HID)", "Unavailable — falling back to /dev/uinput without native HID motion/haptics.", DiagnosticSeverity.Warning, "update_rules", "Update System Rules"));

        if (rules.InstalledRulesVersion >= rules.RequiredRulesVersion)
        {
            items.Add(new DiagnosticCheckItem("udev", "System udev Rules", $"Installed v{rules.InstalledRulesVersion} (up to date).", DiagnosticSeverity.Ok));
        }
        else if (rules.InstalledRulesVersion == 0)
        {
            items.Add(new DiagnosticCheckItem("udev", "System udev Rules", $"Missing (required v{rules.RequiredRulesVersion}). Install rules for full controller permissions.", DiagnosticSeverity.Warning, "update_rules", "Update System Rules"));
        }
        else
        {
            items.Add(new DiagnosticCheckItem("udev", "System udev Rules", $"Update available: v{rules.InstalledRulesVersion} → v{rules.RequiredRulesVersion}.", DiagnosticSeverity.Warning, "update_rules", "Update System Rules"));
        }

        var btPresent = status?.BluetoothAdapterAvailable ?? Switch2.Ble.LinuxBleScanner.HasSystemBluetoothAdapter();
        if (btPresent)
        {
            var macText = !string.IsNullOrWhiteSpace(status?.BluetoothAdapterMac) ? $" ({status.BluetoothAdapterMac})" : string.Empty;
            var monText = status?.BlePassiveMonitorActive == true
                ? "Passive AdvertisementMonitor1 active"
                : "Active LE discovery / ready for pairing";
            items.Add(new DiagnosticCheckItem("bt", "Bluetooth Adapter", $"Detected{macText} · {monText}.", DiagnosticSeverity.Ok));
        }
        else
        {
            items.Add(new DiagnosticCheckItem("bt", "Bluetooth Adapter", "No Bluetooth adapter found in /sys/class/bluetooth (USB-C still works).", DiagnosticSeverity.Warning));
        }

        items.Add(AreBleIntervalsOptimized()
            ? new DiagnosticCheckItem("ble_latency", "BLE Polling Intervals", "Optimized low-latency BlueZ [LE] intervals configured (67–133 Hz).", DiagnosticSeverity.Ok)
            : new DiagnosticCheckItem("ble_latency", "BLE Polling Intervals", "Using BlueZ default polling intervals (~18 Hz). Update system rules to tune to 67–133 Hz.", DiagnosticSeverity.Info, "update_rules", "Update System Rules"));

        if (status != null)
        {
            items.Add(status.MotionServerRunning
                ? new DiagnosticCheckItem("dsu", "DSU Motion Server", $"Listening on {status.MotionServerEndpoint} (Cemuhook UDP).", DiagnosticSeverity.Ok)
                : new DiagnosticCheckItem("dsu", "DSU Motion Server", "Disabled or stopped.", DiagnosticSeverity.Info));
        }

        var requiredLibs = new (string Soname, string Label, bool Required)[]
        {
            ("libhidapi-hidraw.so.0", "HIDAPI", true),
            ("libusb-1.0.so.0", "libusb 1.0", true),
            ("libpulse-simple.so.0", "PulseAudio / PipeWire", true),
            ("libgtk-4.so.1", "GTK4", false),
            ("libadwaita-1.so.0", "Libadwaita", false)
        };

        var missingReq = new System.Collections.Generic.List<string>();
        var presentOpt = new System.Collections.Generic.List<string>();
        foreach (var (so, label, req) in requiredLibs)
        {
            if (NativeLibrary.TryLoad(so, out var h))
            {
                NativeLibrary.Free(h);
                if (!req) presentOpt.Add(label);
            }
            else if (req)
            {
                missingReq.Add($"{label} ({so})");
            }
        }

        if (missingReq.Count == 0)
        {
            var optNote = presentOpt.Count > 0 ? $" · Native UI: {string.Join(", ", presentOpt)}" : " · Avalonia/KDE fallback";
            items.Add(new DiagnosticCheckItem("libs", "Native Runtime Libraries", $"All required libraries loaded{optNote}.", DiagnosticSeverity.Ok));
        }
        else
        {
            items.Add(new DiagnosticCheckItem("libs", "Native Runtime Libraries", $"Missing: {string.Join(", ", missingReq)}.", DiagnosticSeverity.Error));
        }

        return items;
    }

    public static bool AreBleIntervalsOptimized(string confPath = DefaultBluetoothConfPath)
    {
        if (!File.Exists(confPath))
        {
            return false;
        }

        try
        {
            var inLe = false;
            var hasMin = false;
            var hasMax = false;
            var hasLat = false;
            foreach (var raw in File.ReadLines(confPath))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    inLe = string.Equals(line, "[LE]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inLe) continue;
                if (line.StartsWith("MinConnectionInterval", StringComparison.OrdinalIgnoreCase) && line.Contains('='))
                {
                    if (int.TryParse(line[(line.IndexOf('=') + 1)..].Trim(), out var v) && v > 0 && v <= 12) hasMin = true;
                }
                else if (line.StartsWith("MaxConnectionInterval", StringComparison.OrdinalIgnoreCase) && line.Contains('='))
                {
                    if (int.TryParse(line[(line.IndexOf('=') + 1)..].Trim(), out var v) && v > 0 && v <= 20) hasMax = true;
                }
                else if (line.StartsWith("ConnectionLatency", StringComparison.OrdinalIgnoreCase) && line.Contains('='))
                {
                    if (int.TryParse(line[(line.IndexOf('=') + 1)..].Trim(), out var v) && v == 0) hasLat = true;
                }
            }
            return hasMin && hasMax && hasLat;
        }
        catch
        {
            return false;
        }
    }

    public static SystemRulesStatus CheckStatus(
        string rules70Path = DefaultRules70Path,
        string rules99Path = DefaultRules99Path)
    {
        var installedVer = ReadInstalledRulesVersion(rules70Path, rules99Path);
        var uinputOk = CanOpenUinput();
        var uhidOk = LinuxUhidNative.CanOpenUhid();
        var isUpToDate = installedVer >= CurrentUdevRulesVersion && uinputOk && uhidOk;

        string summary;
        if (isUpToDate)
        {
            summary = $"System udev rules v{installedVer} and /dev/uinput + /dev/uhid permissions are active.";
        }
        else if (!uinputOk)
        {
            summary = "System permissions missing (/dev/uinput). Click 'Update System Rules' to enable virtual controllers, native Switch Pro/DualSense HID, Gyro & HD Rumble.";
        }
        else if (installedVer == 0)
        {
            summary = "BetterJoy2 udev rules are not installed (/dev/uhid unavailable). Click 'Update System Rules' to enable native Switch Pro/DualSense HID, Gyro & HD Rumble.";
        }
        else if (installedVer < CurrentUdevRulesVersion)
        {
            summary = $"System udev rules update available (v{installedVer} -> v{CurrentUdevRulesVersion}): enables UPower controller names (gaming-input), 90–133 Hz (7.5 ms) live BLE polling & /dev/uhid HD Rumble.";
        }
        else
        {
            summary = "/dev/uhid permissions are not active yet. Click 'Update System Rules' to load uhid and apply device ACLs.";
        }

        return new SystemRulesStatus(
            IsUpToDate: isUpToDate,
            InstalledRulesVersion: installedVer,
            RequiredRulesVersion: CurrentUdevRulesVersion,
            UinputAccessible: uinputOk,
            UhidAccessible: uhidOk,
            Summary: summary);
    }

    public static async Task<SystemRulesUpgradeResult> UpgradeSystemRulesAsync(CancellationToken ct = default)
    {
        var tempDir = Directory.CreateTempSubdirectory("betterjoy-udev-");
        try
        {
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(
                    tempDir.FullName,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            var rule70Path = Path.Combine(tempDir.FullName, "70-betterjoy.rules");
            var rule99Path = Path.Combine(tempDir.FullName, "99-betterjoy-uinput.rules");
            var scriptPath = Path.Combine(tempDir.FullName, "apply-rules.sh");

            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(rule70Path, GetEmbeddedRuleContent("70-betterjoy.rules").Replace("\r\n", "\n"), utf8NoBom, ct);
            await File.WriteAllTextAsync(rule99Path, GetEmbeddedRuleContent("99-betterjoy-uinput.rules").Replace("\r\n", "\n"), utf8NoBom, ct);

            const string applyScript = """
                #!/bin/sh
                set -eu
                SRC_DIR="$1"
                rm -f /etc/udev/rules.d/99-betterjoy.rules
                install -m 0644 "$SRC_DIR/70-betterjoy.rules" /etc/udev/rules.d/70-betterjoy.rules
                install -m 0644 "$SRC_DIR/99-betterjoy-uinput.rules" /etc/udev/rules.d/99-betterjoy-uinput.rules
                mkdir -p /etc/modules-load.d
                printf 'uinput\nuhid\n' > /etc/modules-load.d/betterjoy.conf
                chmod 0644 /etc/modules-load.d/betterjoy.conf
                modprobe uinput >/dev/null 2>&1 || true
                modprobe uhid >/dev/null 2>&1 || true
                udevadm control --reload-rules
                udevadm trigger --subsystem-match=misc --subsystem-match=hidraw --subsystem-match=usb --subsystem-match=input --subsystem-match=power_supply --subsystem-match=bluetooth || true
                udevadm settle --timeout=3 || true
                if [ ! -d /sys/kernel/debug/bluetooth ]; then
                  mount -t debugfs debugfs /sys/kernel/debug >/dev/null 2>&1 || true
                fi
                for d in /sys/kernel/debug/bluetooth/hci*; do
                  if [ -d "$d" ] && [ -w "$d/conn_min_interval" ]; then
                    echo 6 > "$d/conn_min_interval" 2>/dev/null || true
                    echo 9 > "$d/conn_max_interval" 2>/dev/null || true
                    echo 0 > "$d/conn_latency" 2>/dev/null || true
                  fi
                done
                if [ -f /etc/bluetooth/main.conf ] && command -v python3 >/dev/null 2>&1; then
                  python3 - <<'PY' || true
                import re
                path = "/etc/bluetooth/main.conf"
                with open(path, "r", encoding="utf-8") as f:
                    text = f.read()
                desired = {
                    "MinConnectionInterval": "6",
                    "MaxConnectionInterval": "9",
                    "ConnectionLatency": "0",
                }
                lines = text.splitlines(True)
                out = []
                in_le = False
                seen_le = False
                found = set()
                for line in lines:
                    s = line.strip()
                    if s.startswith("[") and s.endswith("]"):
                        if in_le:
                            for k, v in desired.items():
                                if k not in found:
                                    out.append(f"{k}={v}\n")
                                    found.add(k)
                        in_le = s.lower() == "[le]"
                        if in_le:
                            seen_le = True
                        out.append(line)
                        continue
                    if in_le:
                        m = re.match(r"^\s*#?\s*(MinConnectionInterval|MaxConnectionInterval|ConnectionLatency)\s*=", line)
                        if m:
                            k = m.group(1)
                            if k not in found:
                                # Preserve active user overrides; tighten MaxConnectionInterval if > 9 or commented out
                                if line.lstrip().startswith("#"):
                                    out.append(f"{k}={desired[k]}\n")
                                elif k == "MaxConnectionInterval":
                                    vm = re.search(r"=\s*(\d+)", line)
                                    if vm and int(vm.group(1)) > int(desired[k]):
                                        out.append(f"{k}={desired[k]}\n")
                                    else:
                                        out.append(line)
                                else:
                                    out.append(line)
                                found.add(k)
                            continue
                    out.append(line)
                if in_le:
                    for k, v in desired.items():
                        if k not in found:
                            out.append(f"{k}={v}\n")
                elif not seen_le:
                    if out and not out[-1].endswith("\n"):
                        out.append("\n")
                    out.append("\n[LE]\n")
                    for k, v in desired.items():
                        out.append(f"{k}={v}\n")
                new_text = "".join(out)
                if new_text != text:
                    with open(path, "w", encoding="utf-8") as f:
                        f.write(new_text)
                PY
                fi
                """;
            await File.WriteAllTextAsync(scriptPath, applyScript.Replace("\r\n", "\n") + "\n", utf8NoBom, ct);

            if (OperatingSystem.IsLinux())
            {
                const UnixFileMode mode644 =
                    UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.GroupRead | UnixFileMode.OtherRead;
                const UnixFileMode mode755 =
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
                File.SetUnixFileMode(rule70Path, mode644);
                File.SetUnixFileMode(rule99Path, mode644);
                File.SetUnixFileMode(scriptPath, mode755);
            }

            ProcessStartInfo psi;
            var useInteractiveTty = false;

            if (GetEuid() == 0)
            {
                psi = new ProcessStartInfo("/bin/sh");
                psi.ArgumentList.Add(scriptPath);
                psi.ArgumentList.Add(tempDir.FullName);
            }
            else if (FindExecutable("pkexec") is { } pkexecPath)
            {
                psi = new ProcessStartInfo(pkexecPath);
                psi.ArgumentList.Add("/bin/sh");
                psi.ArgumentList.Add(scriptPath);
                psi.ArgumentList.Add(tempDir.FullName);
            }
            else if (FindExecutable("sudo") is { } sudoPath)
            {
                psi = new ProcessStartInfo(sudoPath);
                psi.ArgumentList.Add("/bin/sh");
                psi.ArgumentList.Add(scriptPath);
                psi.ArgumentList.Add(tempDir.FullName);
                useInteractiveTty = !Console.IsInputRedirected;
            }
            else
            {
                var current = CheckStatus();
                return new SystemRulesUpgradeResult(
                    Ok: false,
                    Message: "Neither pkexec nor sudo was found to install /etc/udev/rules.d rules.",
                    Status: current);
            }

            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = !useInteractiveTty;
            psi.RedirectStandardError = !useInteractiveTty;

            using var process = Process.Start(psi);
            if (process == null)
            {
                var current = CheckStatus();
                return new SystemRulesUpgradeResult(false, "Failed to launch privilege escalation helper.", current);
            }

            var stderrTask = !useInteractiveTty ? process.StandardError.ReadToEndAsync(ct) : Task.FromResult(string.Empty);
            await process.WaitForExitAsync(ct);
            var stderr = (await stderrTask).Trim();

            if (process.ExitCode != 0)
            {
                var current = CheckStatus();
                var reason = process.ExitCode is 126 or 127
                    ? $"Authorization cancelled or failed (exit {process.ExitCode})."
                    : $"System rules update failed (exit {process.ExitCode}){(string.IsNullOrEmpty(stderr) ? "." : $": {stderr}")}";
                return new SystemRulesUpgradeResult(false, reason, current);
            }

            SystemRulesStatus status = CheckStatus();
            for (var attempt = 0; attempt < 6 && !status.IsUpToDate; attempt++)
            {
                await Task.Delay(150, ct);
                status = CheckStatus();
            }

            var message = status.IsUpToDate
                ? $"System udev rules updated to v{status.InstalledRulesVersion}. UPower controller names, /dev/uinput + /dev/uhid and 90–133 Hz (7.5 ms) live BLE polling are active! Reconnect your Bluetooth controllers once to apply."
                : $"Rules installed (v{status.InstalledRulesVersion}), but /dev/uinput or /dev/uhid is not yet accessible. Try replugging your controller or logging out and back in.";
            return new SystemRulesUpgradeResult(status.IsUpToDate, message, status);
        }
        catch (OperationCanceledException)
        {
            return new SystemRulesUpgradeResult(false, "System rules update cancelled.", CheckStatus());
        }
        catch (Exception ex)
        {
            return new SystemRulesUpgradeResult(false, $"System rules update failed: {ex.Message}", CheckStatus());
        }
        finally
        {
            try
            {
                tempDir.Delete(recursive: true);
            }
            catch
            {
                // Best-effort cleanup of temp staging dir.
            }
        }
    }

    private static string? FindExecutable(string name)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, name))
            .FirstOrDefault(File.Exists);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BetterJoy.Linux.Ipc;

public sealed record IpcRequest(string Method, string? Arg1 = null, string? Arg2 = null, int TimeoutSec = 15);
public sealed record IpcResponse(bool Ok, string? Error = null, JsonElement? Data = null);

public static class LinuxDaemonIpcPaths
{
    public static string SocketPath
    {
        get
        {
            var runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            var baseDir = !string.IsNullOrWhiteSpace(runtimeDir) ? runtimeDir : "/tmp";
            return Path.Combine(baseDir, "betterjoy.sock");
        }
    }
}

/// <summary>
/// Local Unix domain socket IPC server allowing the CLI and Avalonia GUI
/// to query and control a running <c>betterjoy run</c> daemon.
/// </summary>
public sealed class LinuxDaemonIpcServer : IDisposable
{
    private readonly BetterJoyLinuxEngine _engine;
    private readonly string _socketPath;
    private readonly Action? _onShowUi;
    private readonly Action? _onShutdownRequested;
    private Socket? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

    public string SocketPath => _socketPath;

    public LinuxDaemonIpcServer(
        BetterJoyLinuxEngine engine,
        string? socketPath = null,
        Action? onShowUi = null,
        Action? onShutdownRequested = null)
    {
        _engine = engine;
        _socketPath = socketPath ?? LinuxDaemonIpcPaths.SocketPath;
        _onShowUi = onShowUi;
        _onShutdownRequested = onShutdownRequested;
    }

    public void Start()
    {
        if (File.Exists(_socketPath))
        {
            File.Delete(_socketPath);
        }

        var dir = Path.GetDirectoryName(_socketPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(_socketPath));
        _listener.Listen(8);

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _acceptTask = Task.Run(() => AcceptLoopAsync(ct), ct);
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { continue; }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(Socket client, CancellationToken ct)
    {
        using (client)
        await using (var stream = new NetworkStream(client, ownsSocket: false))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        await using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true })
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line)) return;

            IpcResponse response;
            try
            {
                var req = JsonSerializer.Deserialize<IpcRequest>(line);
                if (req == null)
                {
                    response = new IpcResponse(false, "Invalid request payload.");
                }
                else
                {
                    response = await DispatchAsync(req, ct);
                }
            }
            catch (Exception e)
            {
                response = new IpcResponse(false, e.Message);
            }

            await writer.WriteLineAsync(JsonSerializer.Serialize(response));
        }
    }

    private async Task<IpcResponse> DispatchAsync(IpcRequest req, CancellationToken ct)
    {
        switch (req.Method)
        {
            case "status":
                return Ok(_engine.GetStatus());

            case "logs.tail":
                var count = int.TryParse(req.Arg1, out var n) ? Math.Clamp(n, 1, 300) : 100;
                return Ok(_engine.GetRecentLogs(count));

            case "pair":
                var paired = await _engine.PairSwitch2Async(TimeSpan.FromSeconds(Math.Clamp(req.TimeoutSec, 3, 120)), ct);
                return Ok(new { paired });

            case "join":
            case "split":
                if (string.IsNullOrEmpty(req.Arg1)) return new IpcResponse(false, "Missing controller id/path.");
                return Ok(new { changed = _engine.JoinOrSplit(req.Arg1) });

            case "locate":
                if (string.IsNullOrEmpty(req.Arg1)) return new IpcResponse(false, "Missing controller id/path.");
                return Ok(new { ok = _engine.Locate(req.Arg1) });

            case "disconnect":
                if (string.IsNullOrEmpty(req.Arg1)) return new IpcResponse(false, "Missing controller id/path.");
                return Ok(new { ok = _engine.Disconnect(req.Arg1) });

            case "controller.mode":
                if (string.IsNullOrEmpty(req.Arg1))
                    return new IpcResponse(false, "Usage: controller.mode <id|path> <default|xbox360|ds4|dualsense|switchpro|none>");
                return Ok(new { ok = _engine.SetControllerOutputMode(req.Arg1, req.Arg2) });

            case "controller.gyro":
                if (string.IsNullOrEmpty(req.Arg1))
                    return new IpcResponse(false, "Usage: controller.gyro <id|path> <default|none|mouse|joy_left|joy_right>");
                return Ok(new { ok = _engine.SetControllerGyroMode(req.Arg1, req.Arg2) });

            case "controller.optical_mouse":
                if (string.IsNullOrEmpty(req.Arg1))
                    return new IpcResponse(false, "Usage: controller.optical_mouse <id|path> <default|true|false>");
                return Ok(new { ok = _engine.SetControllerOpticalMouse(req.Arg1, req.Arg2) });

            case "config.get":
                return Ok(_engine.ConfigProvider.GetAll());

            case "config.set":
                if (string.IsNullOrEmpty(req.Arg1) || req.Arg2 == null)
                    return new IpcResponse(false, "Usage: config.set <key> <value>");
                _engine.SetConfigValue(req.Arg1, req.Arg2);
                return Ok(new { key = req.Arg1, value = req.Arg2 });

            case "system.reload_rules":
                _engine.RefreshVirtualControllersAfterRulesUpdate();
                return Ok(_engine.GetStatus());

            case "ui.show":
                if (_onShowUi != null)
                {
                    _onShowUi();
                    return Ok(new { shown = true });
                }
                return Ok(new { shown = false });

            case "shutdown":
                if (_onShutdownRequested == null)
                {
                    return new IpcResponse(false, "Shutdown not supported by this host.");
                }
                var shutdownCallback = _onShutdownRequested;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(60).ConfigureAwait(false);
                    shutdownCallback();
                });
                return Ok(new { shuttingDown = true });

            default:
                return new IpcResponse(false, $"Unknown IPC method '{req.Method}'.");
        }
    }

    private static IpcResponse Ok<T>(T value)
        => new(true, null, JsonSerializer.SerializeToElement(value));

    public void Dispose()
    {
        _cts?.Cancel();
        try { _listener?.Close(); } catch { }
        try { _listener?.Dispose(); } catch { }
        _listener = null;
        try { _acceptTask?.Wait(300); } catch { }
        _cts?.Dispose();
        try { if (File.Exists(_socketPath)) File.Delete(_socketPath); } catch { }
    }
}

public sealed class LinuxDaemonIpcClient(string? socketPath = null)
{
    private readonly string _socketPath = socketPath ?? LinuxDaemonIpcPaths.SocketPath;

    public bool IsDaemonAvailable() => File.Exists(_socketPath);

    public async Task<IpcResponse> CallAsync(IpcRequest request, CancellationToken ct = default)
    {
        using var sock = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await sock.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), ct);

        await using var stream = new NetworkStream(sock, ownsSocket: false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };

        await writer.WriteLineAsync(JsonSerializer.Serialize(request));
        var line = await reader.ReadLineAsync(ct)
            ?? throw new IOException("Daemon closed IPC connection without responding.");

        return JsonSerializer.Deserialize<IpcResponse>(line)
            ?? throw new IOException("Invalid IPC response JSON.");
    }

    public async Task<EngineStatusSnapshot?> TryGetStatusAsync(CancellationToken ct = default)
    {
        if (!IsDaemonAvailable()) return null;
        try
        {
            var resp = await CallAsync(new IpcRequest("status"), ct);
            if (!resp.Ok || resp.Data == null) return null;
            return resp.Data.Value.Deserialize<EngineStatusSnapshot>();
        }
        catch
        {
            return null;
        }
    }

    public async Task<bool> TryShowUiAsync(int timeoutMs = 1000)
    {
        if (!IsDaemonAvailable()) return false;
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            var resp = await CallAsync(new IpcRequest("ui.show"), cts.Token).ConfigureAwait(false);
            return resp.Ok
                && resp.Data != null
                && resp.Data.Value.TryGetProperty("shown", out var shown)
                && shown.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> TryRequestShutdownAsync(int timeoutMs = 2000)
    {
        if (!IsDaemonAvailable()) return false;
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            var resp = await CallAsync(new IpcRequest("shutdown"), cts.Token).ConfigureAwait(false);
            return resp.Ok;
        }
        catch
        {
            return false;
        }
    }
}

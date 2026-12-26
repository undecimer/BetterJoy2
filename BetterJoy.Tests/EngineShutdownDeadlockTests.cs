using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using BetterJoy.Linux;
using Xunit;

namespace BetterJoy.Tests;

public sealed class EngineShutdownDeadlockTests
{
    private sealed class BlockingSynchronizationContext : SynchronizationContext
    {
        private readonly List<(SendOrPostCallback Callback, object? State)> _posted = [];

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_posted)
            {
                _posted.Add((d, state));
            }
        }
    }

    private static int GetFreeUdpPort()
    {
        using var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        sock.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)sock.LocalEndPoint!).Port;
    }

    [Fact]
    public void StopAsync_And_Dispose_DoNotDeadlock_OnBlockedSyncContext()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"betterjoy-shutdown-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var configPath = Path.Combine(tempDir, "config.json");
        var logPath = Path.Combine(tempDir, "betterjoy.log");

        try
        {
            var port = GetFreeUdpPort();
            var cfg = new Dictionary<string, string>
            {
                ["IP"] = "127.0.0.1",
                ["Port"] = port.ToString(),
                ["MotionServer"] = "true",
                ["UseHidHide"] = "false"
            };
            File.WriteAllText(configPath, JsonSerializer.Serialize(cfg));

            Exception? threadError = null;
            var finished = new ManualResetEventSlim(false);

            var uiThread = new Thread(() =>
            {
                var prevCtx = SynchronizationContext.Current;
                var blockingCtx = new BlockingSynchronizationContext();
                SynchronizationContext.SetSynchronizationContext(blockingCtx);
                try
                {
                    using var engine = new BetterJoyLinuxEngine(configPath, logPath);
                    engine.Start();
                    engine.StopAsync().GetAwaiter().GetResult();
                    engine.Dispose();
                }
                catch (Exception ex)
                {
                    threadError = ex;
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(prevCtx);
                    finished.Set();
                }
            })
            {
                IsBackground = true,
                Name = "blocked-ui-sync-ctx-test"
            };

            uiThread.Start();

            Assert.True(finished.Wait(TimeSpan.FromSeconds(5)), "Engine StopAsync/Dispose deadlocked under a blocked SynchronizationContext.");
            Assert.Null(threadError);

            var logText = File.ReadAllText(logPath);
            Assert.Contains("Motion server stopped.", logText);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}

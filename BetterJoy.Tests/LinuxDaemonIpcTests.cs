using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.Linux;
using BetterJoy.Linux.Ipc;
using Xunit;

namespace BetterJoy.Tests;

public class LinuxDaemonIpcTests
{
    private static string TempSocketPath()
        => Path.Combine("/tmp", $"bj-test-{Guid.NewGuid():N}.sock");

    [Fact]
    public async Task UiShow_InvokesCallbackWhenWired_AndReturnsFalseWhenUnwired()
    {
        var sockPath = TempSocketPath();
        try
        {
            using var engine = new BetterJoyLinuxEngine();
            var shownCount = 0;

            using (var server = new LinuxDaemonIpcServer(
                engine,
                sockPath,
                onShowUi: () => Interlocked.Increment(ref shownCount)))
            {
                server.Start();
                var client = new LinuxDaemonIpcClient(sockPath);

                var ok = await client.TryShowUiAsync(1500);
                Assert.True(ok);
                Assert.Equal(1, Volatile.Read(ref shownCount));
            }

            using (var headlessServer = new LinuxDaemonIpcServer(engine, sockPath))
            {
                headlessServer.Start();
                var client = new LinuxDaemonIpcClient(sockPath);

                var ok = await client.TryShowUiAsync(1500);
                Assert.False(ok);
            }
        }
        finally
        {
            try { if (File.Exists(sockPath)) File.Delete(sockPath); } catch { }
        }
    }

    [Fact]
    public async Task Shutdown_InvokesCallbackAsynchronously_AndFailsWhenUnwired()
    {
        var sockPath = TempSocketPath();
        try
        {
            using var engine = new BetterJoyLinuxEngine();
            var shutdownTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            using (var server = new LinuxDaemonIpcServer(
                engine,
                sockPath,
                onShutdownRequested: () => shutdownTcs.TrySetResult()))
            {
                server.Start();
                var client = new LinuxDaemonIpcClient(sockPath);

                var ok = await client.TryRequestShutdownAsync(1500);
                Assert.True(ok);

                var completed = await Task.WhenAny(shutdownTcs.Task, Task.Delay(2000));
                Assert.Same(shutdownTcs.Task, completed);
            }

            using (var unwiredServer = new LinuxDaemonIpcServer(engine, sockPath))
            {
                unwiredServer.Start();
                var client = new LinuxDaemonIpcClient(sockPath);

                var resp = await client.CallAsync(new IpcRequest("shutdown"));
                Assert.False(resp.Ok);
                Assert.False(await client.TryRequestShutdownAsync(1500));
            }
        }
        finally
        {
            try { if (File.Exists(sockPath)) File.Delete(sockPath); } catch { }
        }
    }
}

using System;
using BetterJoy.Controller.Switch2;
using BetterJoy.HIDApi;
using BetterJoy.Logging;

namespace BetterJoy.Platform;

public readonly record struct Pro2AudioOptions(
    bool OutputEnabled,
    bool UsbMicEnabled,
    bool AutoSwitchUsbMic,
    bool MirrorSystemAudio = true);

public interface ISwitch2AudioBridge : IDisposable
{
    bool IsRunning { get; }
    void Start();
    void Stop();
    void NotifyStateChanged();
}

public interface IAudioLoopbackSource : IDisposable
{
    /// <summary>
    /// Reads interleaved 48 kHz stereo signed 16-bit PCM frames into <paramref name="destination"/>.
    /// Returns the number of shorts read, or 0 if no audio is currently available.
    /// </summary>
    int ReadSamples(Span<short> destination);
}

public interface ISwitch2PlatformProvider
{
    ISwitch2Transport CreateUsbTransport(Device device, ushort productId, ILogger? logger);
    ISwitch2AudioBridge? CreateAudioBridge(ISwitch2Transport transport, Func<Pro2AudioOptions> getOptions, Action<string, LogLevel> log);
    IDisposable? StartBleDiscovery(ILogger? logger, JoyconManager manager, IControllerUiHost uiHost);
}

public sealed class NullSwitch2PlatformProvider : ISwitch2PlatformProvider
{
    public static readonly NullSwitch2PlatformProvider Instance = new();

    public ISwitch2Transport CreateUsbTransport(Device device, ushort productId, ILogger? logger)
        => throw new NotSupportedException("No Switch 2 USB transport registered for this platform.");

    public ISwitch2AudioBridge? CreateAudioBridge(ISwitch2Transport transport, Func<Pro2AudioOptions> getOptions, Action<string, LogLevel> log)
        => null;

    public IDisposable? StartBleDiscovery(ILogger? logger, JoyconManager manager, IControllerUiHost uiHost)
        => null;
}

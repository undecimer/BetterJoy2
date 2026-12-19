using System;
using System.Runtime.InteropServices;
using System.Threading;
using BetterJoy.Controller.Switch2;
using BetterJoy.Logging;
using BetterJoy.Platform;

namespace BetterJoy.Linux.Switch2.Audio;

/// <summary>
/// P/Invoke bindings to libpulse-simple.so.0 (served natively by PipeWire on Fedora/Arch/Ubuntu/SteamOS).
/// Captures desktop monitor audio (@DEFAULT_MONITOR@) at 48 kHz stereo s16le for BLE Opus CELT
/// streaming and USB-C headphone bridging.
/// </summary>
public sealed partial class LinuxPulseSimpleLoopback : IAudioLoopbackSource
{
    private const string Lib = "libpulse-simple.so.0";
    private const int PA_SAMPLE_S16LE = 3;
    private const int PA_STREAM_PLAYBACK = 1;
    private const int PA_STREAM_RECORD = 2;

    [StructLayout(LayoutKind.Sequential)]
    internal struct PaSampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PaBufferAttr
    {
        public uint MaxLength;
        public uint TargetLength;
        public uint Prebuf;
        public uint MinReq;
        public uint FragSize;
    }

    [LibraryImport(Lib, EntryPoint = "pa_simple_new", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IntPtr SimpleNew(
        string? server,
        string name,
        int dir,
        string? dev,
        string streamName,
        ref PaSampleSpec ss,
        IntPtr channelMap,
        ref PaBufferAttr attr,
        out int error);

    [LibraryImport(Lib, EntryPoint = "pa_simple_read")]
    internal static partial int SimpleRead(IntPtr s, ref byte data, nuint bytes, out int error);

    [LibraryImport(Lib, EntryPoint = "pa_simple_write")]
    internal static partial int SimpleWrite(IntPtr s, ref byte data, nuint bytes, out int error);

    [LibraryImport(Lib, EntryPoint = "pa_simple_free")]
    internal static partial void SimpleFree(IntPtr s);

    private readonly BleOpusAudioStreamer.ShortRingBuffer _ring;
    private readonly Action<string, LogLevel> _log;
    private readonly CancellationTokenSource _cts = new();
    private readonly IntPtr _handle;
    private readonly Thread? _readerThread;
    private bool _disposed;

    public LinuxPulseSimpleLoopback(string? monitorDevice, Action<string, LogLevel> log)
    {
        _log = log;
        _ring = new BleOpusAudioStreamer.ShortRingBuffer(
            BleOpusAudioStreamer.RingCapacityShorts,
            BleOpusAudioStreamer.MaxBufferedShorts);

        var spec = new PaSampleSpec
        {
            Format = PA_SAMPLE_S16LE,
            Rate = Ns2Protocol.AudioSampleRate,
            Channels = Ns2Protocol.AudioChannels
        };

        var attr = new PaBufferAttr
        {
            MaxLength = uint.MaxValue,
            TargetLength = uint.MaxValue,
            Prebuf = uint.MaxValue,
            MinReq = uint.MaxValue,
            FragSize = 1920 // 10 ms @ 48 kHz stereo s16le
        };

        _handle = SimpleNew(
            null,
            "BetterJoy2",
            PA_STREAM_RECORD,
            string.IsNullOrWhiteSpace(monitorDevice) ? "@DEFAULT_MONITOR@" : monitorDevice,
            "Switch 2 Pro Controller Audio",
            ref spec,
            IntPtr.Zero,
            ref attr,
            out var err);

        if (_handle == IntPtr.Zero)
        {
            _log($"PipeWire/Pulse loopback open failed (error {err}).", LogLevel.Warning);
            return;
        }

        _readerThread = new Thread(ReadLoop)
        {
            IsBackground = true,
            Name = "pw-ble-loopback"
        };
        _readerThread.Start();
    }

    public bool IsOpen => _handle != IntPtr.Zero;

    private void ReadLoop()
    {
        var byteBuf = new byte[1920];
        var ct = _cts.Token;

        while (!ct.IsCancellationRequested && _handle != IntPtr.Zero)
        {
            var ret = SimpleRead(_handle, ref MemoryMarshal.GetArrayDataReference(byteBuf), (nuint)byteBuf.Length, out _);
            if (ret < 0)
            {
                break;
            }

            var shorts = MemoryMarshal.Cast<byte, short>(byteBuf.AsSpan());
            _ring.PushInterleaved(shorts);
        }
    }

    public int ReadSamples(Span<short> destination)
    {
        return _ring.TryPopExact(destination) ? destination.Length : 0;
    }

    public static IntPtr OpenPlayback(string sinkName, string streamName, out int error)
    {
        var spec = new PaSampleSpec
        {
            Format = PA_SAMPLE_S16LE,
            Rate = Ns2Protocol.AudioSampleRate,
            Channels = Ns2Protocol.AudioChannels
        };

        var attr = new PaBufferAttr
        {
            MaxLength = uint.MaxValue,
            TargetLength = 3840, // 20 ms target latency
            Prebuf = uint.MaxValue,
            MinReq = uint.MaxValue,
            FragSize = uint.MaxValue
        };

        return SimpleNew(null, "BetterJoy2", PA_STREAM_PLAYBACK, sinkName, streamName, ref spec, IntPtr.Zero, ref attr, out error);
    }

    public static IntPtr OpenRecord(string sourceName, string streamName, out int error)
    {
        var spec = new PaSampleSpec
        {
            Format = PA_SAMPLE_S16LE,
            Rate = Ns2Protocol.AudioSampleRate,
            Channels = Ns2Protocol.AudioChannels
        };

        var attr = new PaBufferAttr
        {
            MaxLength = uint.MaxValue,
            TargetLength = uint.MaxValue,
            Prebuf = uint.MaxValue,
            MinReq = uint.MaxValue,
            FragSize = 1920
        };

        return SimpleNew(null, "BetterJoy2", PA_STREAM_RECORD, sourceName, streamName, ref spec, IntPtr.Zero, ref attr, out error);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _readerThread?.Join(500);
        if (_handle != IntPtr.Zero)
        {
            try { SimpleFree(_handle); } catch { }
        }
        _cts.Dispose();
    }
}

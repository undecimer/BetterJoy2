using System;
using System.Diagnostics;
using System.Threading;
using BetterJoy.Logging;
using BetterJoy.Platform;
using Concentus;
using Concentus.Enums;

namespace BetterJoy.Controller.Switch2;

/// <summary>
/// Cross-platform Switch 2 Pro Controller BLE headphone audio streamer.
/// Encodes 48 kHz stereo 20 ms PCM frames as 96 kbps CBR CELT-only Opus (240 B)
/// via Concentus and streams split 120 B chunks over GATT handle 0x002C
/// after enabling audio on 0x0032.
/// </summary>
public sealed class BleOpusAudioStreamer : ISwitch2AudioBridge
{
    public const int PcmFrameShorts = Ns2Protocol.AudioFrameSamplesPerChannel * Ns2Protocol.AudioChannels; // 1920 shorts = 20 ms @ 48 kHz stereo
    public const int RingCapacityShorts = PcmFrameShorts * 6; // 120 ms capacity
    public const int MaxBufferedShorts = PcmFrameShorts * 2;  // 40 ms max latency cap
    private const int MaxConsecutiveBleFailures = 16;

    private readonly ISwitch2Transport _transport;
    private readonly Func<IAudioLoopbackSource?> _createLoopback;
    private readonly Action<string, LogLevel> _log;
    private readonly object _lifecycleLock = new();

    private CancellationTokenSource? _cts;
    private Thread? _workerThread;
    private bool _disposed;

    public bool IsRunning
    {
        get
        {
            lock (_lifecycleLock)
            {
                return _workerThread is { IsAlive: true };
            }
        }
    }

    public BleOpusAudioStreamer(
        ISwitch2Transport transport,
        Func<IAudioLoopbackSource?> createLoopback,
        Action<string, LogLevel> log)
    {
        _transport = transport;
        _createLoopback = createLoopback;
        _log = log;
    }

    public void NotifyStateChanged() { }

    public void Start()
    {
        lock (_lifecycleLock)
        {
            if (_disposed || _workerThread is { IsAlive: true })
            {
                return;
            }

            if (!_transport.SupportsBleAudio)
            {
                return;
            }

            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            _workerThread = new Thread(() => RunLoop(ct))
            {
                IsBackground = true,
                Name = "Switch2-BleOpusAudio",
                Priority = ThreadPriority.AboveNormal
            };
            _workerThread.Start();
        }
    }

    public void Stop()
    {
        Thread? thread;
        lock (_lifecycleLock)
        {
            _cts?.Cancel();
            thread = _workerThread;
            _workerThread = null;
        }

        if (thread is { IsAlive: true } && thread != Thread.CurrentThread)
        {
            thread.Join(1000);
        }

        lock (_lifecycleLock)
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void RunLoop(CancellationToken ct)
    {
        IAudioLoopbackSource? loopback = null;
        var encoder = CreateCeltEncoder();

        var pcmFrame = new short[PcmFrameShorts];
        var silenceFrame = new short[PcmFrameShorts];
        var opusPacket = new byte[Ns2Protocol.AudioOpusFrameBytes];
        var discardPacket = new byte[Ns2Protocol.AudioOpusFrameBytes];
        var idlePacket = CreateIdlePacket();

        var chunk1 = new byte[3 + Ns2Protocol.AudioBleChunkBytes];
        var chunk2 = new byte[3 + Ns2Protocol.AudioBleChunkBytes];

        RuntimeContext.BeginHighResolutionTimer?.Invoke();
        try
        {
            if (!SendBleSetupSequence(ct))
            {
                return;
            }

            loopback = _createLoopback();
            _log("BLE headphone Opus audio stream started (48 kHz stereo 96 kbps CELT).", LogLevel.Info);

            var tickFreq = Stopwatch.Frequency;
            var frameTicks = tickFreq / 50; // 20 ms
            var halfTicks = frameTicks / 4; // 5 ms
            var retryTicks = tickFreq;      // 1000 ms

            var primeCount = 0;
            var idleChain = 8;
            var consecutiveFailures = 0;
            var nextFrameTick = Stopwatch.GetTimestamp();
            var nextLoopbackRetry = nextFrameTick + retryTicks;

            while (!ct.IsCancellationRequested)
            {
                WaitUntilTick(nextFrameTick, ct);

                var now = Stopwatch.GetTimestamp();
                if (loopback == null && now >= nextLoopbackRetry)
                {
                    nextLoopbackRetry = now + retryTicks;
                    loopback = _createLoopback();
                }

                ReadOnlySpan<byte> frameToSend;
                if (primeCount < 8)
                {
                    frameToSend = idlePacket;
                    primeCount++;
                }
                else if (loopback != null && loopback.ReadSamples(pcmFrame) == PcmFrameShorts && HasSignal(pcmFrame))
                {
                    var encodedLen = encoder.Encode(
                        pcmFrame.AsSpan(),
                        Ns2Protocol.AudioFrameSamplesPerChannel,
                        opusPacket.AsSpan(),
                        opusPacket.Length);

                    if (encodedLen == Ns2Protocol.AudioOpusFrameBytes && opusPacket[0] == 0xFC)
                    {
                        idleChain = 0;
                        frameToSend = opusPacket;
                    }
                    else
                    {
                        frameToSend = idlePacket;
                    }
                }
                else
                {
                    if (idleChain < 8)
                    {
                        _ = encoder.Encode(
                            silenceFrame.AsSpan(),
                            Ns2Protocol.AudioFrameSamplesPerChannel,
                            discardPacket.AsSpan(),
                            discardPacket.Length);
                        idleChain++;
                    }
                    frameToSend = idlePacket;
                }

                Ns2Protocol.BuildBleAudioChunks(frameToSend, chunk1, chunk2);

                if (!WriteBleChunkWithRetry(chunk1, ref consecutiveFailures, ct))
                {
                    break;
                }

                var afterChunk1 = Stopwatch.GetTimestamp();
                var chunk2Tick = nextFrameTick + halfTicks;
                if (chunk2Tick <= afterChunk1)
                {
                    chunk2Tick = afterChunk1 + halfTicks;
                }
                WaitUntilTick(chunk2Tick, ct);

                if (!WriteBleChunkWithRetry(chunk2, ref consecutiveFailures, ct))
                {
                    break;
                }

                nextFrameTick = AdvanceDeadline(nextFrameTick, frameTicks);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested)
            {
                _log($"BLE audio streamer stopped: {e.Message}", LogLevel.Warning);
            }
        }
        finally
        {
            loopback?.Dispose();
            RuntimeContext.EndHighResolutionTimer?.Invoke();
            _log("BLE headphone audio stream stopped.", LogLevel.Debug);
        }
    }

    public static IOpusEncoder CreateCeltEncoder()
    {
        var encoder = OpusCodecFactory.CreateEncoder(
            Ns2Protocol.AudioSampleRate,
            Ns2Protocol.AudioChannels,
            OpusApplication.OPUS_APPLICATION_RESTRICTED_LOWDELAY);
        encoder.Bitrate = 96000;
        encoder.UseVBR = false;
        encoder.ForceMode = OpusMode.MODE_CELT_ONLY;
        encoder.Bandwidth = OpusBandwidth.OPUS_BANDWIDTH_FULLBAND;
        encoder.ForceChannels = Ns2Protocol.AudioChannels;
        encoder.Complexity = 2;
        return encoder;
    }

    public static byte[] CreateIdlePacket()
    {
        var idlePacket = new byte[Ns2Protocol.AudioOpusFrameBytes];
        idlePacket[0] = 0xFC;
        idlePacket[1] = 0xFF;
        idlePacket[2] = 0xFE;
        return idlePacket;
    }

    public static bool HasSignal(ReadOnlySpan<short> samples)
    {
        for (var i = 0; i < samples.Length; i++)
        {
            if (samples[i] != 0)
            {
                return true;
            }
        }
        return false;
    }

    public static void WaitUntilTick(long targetTick, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var remainingTicks = targetTick - Stopwatch.GetTimestamp();
            if (remainingTicks <= 0)
            {
                return;
            }

            var remainingMs = remainingTicks * 1000.0 / Stopwatch.Frequency;
            if (remainingMs > 2.0)
            {
                Thread.Sleep(1);
            }
            else
            {
                Thread.SpinWait(64);
            }
        }
    }

    public static long AdvanceDeadline(long deadline, long intervalTicks)
    {
        var next = deadline + intervalTicks;
        var now = Stopwatch.GetTimestamp();
        return now - next >= intervalTicks ? now + intervalTicks : next;
    }

    private bool SendBleSetupSequence(CancellationToken ct)
    {
        if (!_transport.WriteBleAudioCommandAsync(Ns2Protocol.BleAudioSetupOne, ct).GetAwaiter().GetResult())
        {
            _log("BLE audio setup step 1 (18:03) failed.", LogLevel.Warning);
            return false;
        }

        if (ct.WaitHandle.WaitOne(25))
        {
            return false;
        }

        if (!_transport.WriteBleAudioCommandAsync(Ns2Protocol.BleAudioSetupTwo, ct).GetAwaiter().GetResult())
        {
            _log("BLE audio setup step 2 (17:02) failed.", LogLevel.Warning);
            return false;
        }

        return !ct.WaitHandle.WaitOne(10);
    }

    private bool WriteBleChunkWithRetry(byte[] chunk, ref int consecutiveFailures, CancellationToken ct)
    {
        var ok = _transport.WriteBleAudioOutputAsync(chunk, ct).GetAwaiter().GetResult();
        if (ok)
        {
            consecutiveFailures = 0;
            return true;
        }

        if (++consecutiveFailures >= MaxConsecutiveBleFailures)
        {
            _log($"BLE audio stream aborted after {consecutiveFailures} failed writes.", LogLevel.Warning);
            return false;
        }

        return true;
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
        }

        Stop();
    }

    public sealed class ShortRingBuffer
    {
        private readonly short[] _buf;
        private readonly int _maxBuffered;
        private readonly object _lock = new();
        private int _head;
        private int _tail;
        private int _count;

        public int Count
        {
            get
            {
                lock (_lock)
                {
                    return _count;
                }
            }
        }

        public ShortRingBuffer(int capacity, int maxBuffered)
        {
            _buf = new short[capacity];
            _maxBuffered = maxBuffered;
        }

        public void PushStereoSample(short left, short right)
        {
            lock (_lock)
            {
                WriteUnsafe(left);
                WriteUnsafe(right);

                if (_count > _maxBuffered)
                {
                    var drop = _count - _maxBuffered;
                    drop -= drop & 1; // keep L/R alignment
                    _head = (_head + drop) % _buf.Length;
                    _count -= drop;
                }
            }
        }

        public void PushInterleaved(ReadOnlySpan<short> samples)
        {
            lock (_lock)
            {
                for (var i = 0; i + 1 < samples.Length; i += 2)
                {
                    WriteUnsafe(samples[i]);
                    WriteUnsafe(samples[i + 1]);
                }

                if (_count > _maxBuffered)
                {
                    var drop = _count - _maxBuffered;
                    drop -= drop & 1;
                    _head = (_head + drop) % _buf.Length;
                    _count -= drop;
                }
            }
        }

        public bool TryPopExact(Span<short> dest)
        {
            lock (_lock)
            {
                if (_count < dest.Length)
                {
                    return false;
                }

                var first = Math.Min(dest.Length, _buf.Length - _head);
                _buf.AsSpan(_head, first).CopyTo(dest);
                if (first < dest.Length)
                {
                    _buf.AsSpan(0, dest.Length - first).CopyTo(dest[first..]);
                }

                _head = (_head + dest.Length) % _buf.Length;
                _count -= dest.Length;
                return true;
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _head = 0;
                _tail = 0;
                _count = 0;
            }
        }

        private void WriteUnsafe(short sample)
        {
            if (_count == _buf.Length)
            {
                _head = (_head + 1) % _buf.Length;
                _count--;
            }

            _buf[_tail] = sample;
            _tail = (_tail + 1) % _buf.Length;
            _count++;
        }
    }
}

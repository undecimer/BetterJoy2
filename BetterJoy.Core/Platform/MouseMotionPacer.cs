using System;
using System.Diagnostics;
using System.Threading;

namespace BetterJoy.Platform;

/// <summary>
/// Adaptive 250 Hz (4 ms) relative mouse motion pacer.
/// Passes fast USB-C packets (&lt;= 8.5 ms average interval) through immediately with zero
/// latency, and smoothly subdivides coarser BLE deltas (~18–60 Hz) across 4 ms ticks with
/// exact integer remainder preservation so cursor motion feels fluid without losing pixels.
/// Uses 0% CPU while idle.
/// </summary>
public sealed class MouseMotionPacer : IDisposable
{
    public const double FastPassthroughMs = 8.5;
    public const double StepIntervalMs = 4.0;
    public const double MaxBurstGapMs = 250.0;

    private readonly Action<int, int> _emit;
    private readonly Func<double> _clockMs;
    private readonly object _lock = new();
    private readonly Thread? _worker;

    private double _emaIntervalMs = 20.0;
    private double _lastEnqueueMs = -1.0;
    private double _pendingX;
    private double _pendingY;
    private int _stepsRemaining;
    private bool _disposed;

    public double CurrentIntervalMs
    {
        get { lock (_lock) return _emaIntervalMs; }
    }

    public MouseMotionPacer(Action<int, int> emit, bool startBackgroundThread = true, Func<double>? clockMs = null)
    {
        _emit = emit ?? throw new ArgumentNullException(nameof(emit));
        _clockMs = clockMs ?? (() => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);

        if (startBackgroundThread)
        {
            _worker = new Thread(RunLoop)
            {
                IsBackground = true,
                Name = "mouse-motion-pacer"
            };
            _worker.Start();
        }
    }

    public void Enqueue(int dx, int dy)
    {
        if (dx == 0 && dy == 0)
        {
            return;
        }

        int emitX = 0;
        int emitY = 0;
        var shouldEmit = false;

        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            var now = _clockMs();
            if (_lastEnqueueMs >= 0.0)
            {
                var sinceLast = now - _lastEnqueueMs;
                if (sinceLast > 0.0 && sinceLast < MaxBurstGapMs)
                {
                    _emaIntervalMs = (_emaIntervalMs * 0.75) + (Math.Clamp(sinceLast, StepIntervalMs, 65.0) * 0.25);
                }
            }
            _lastEnqueueMs = now;

            if (_emaIntervalMs <= FastPassthroughMs || _worker == null)
            {
                // Fast USB-C cadence (or deterministic manual mode): emit immediately 1:1.
                emitX = (int)Math.Round(_pendingX + dx);
                emitY = (int)Math.Round(_pendingY + dy);
                _pendingX = 0;
                _pendingY = 0;
                _stepsRemaining = 0;
                shouldEmit = emitX != 0 || emitY != 0;
            }
            else
            {
                var steps = Math.Clamp((int)Math.Round(_emaIntervalMs / StepIntervalMs), 2, 14);
                _pendingX += dx;
                _pendingY += dy;
                _stepsRemaining = steps;
                (emitX, emitY) = PopStepLocked();
                shouldEmit = emitX != 0 || emitY != 0;
                if (_stepsRemaining > 0)
                {
                    Monitor.Pulse(_lock);
                }
            }
        }

        if (shouldEmit)
        {
            _emit(emitX, emitY);
        }
    }

    /// <summary>
    /// Manually advances one pacer step (intended for unit tests and deterministic stepping).
    /// Returns true if more steps remain.
    /// </summary>
    public bool FlushOneStep()
    {
        int emitX;
        int emitY;
        bool hasMore;

        lock (_lock)
        {
            if (_stepsRemaining <= 0)
            {
                return false;
            }
            (emitX, emitY) = PopStepLocked();
            hasMore = _stepsRemaining > 0;
        }

        if (emitX != 0 || emitY != 0)
        {
            _emit(emitX, emitY);
        }

        return hasMore;
    }

    private (int X, int Y) PopStepLocked()
    {
        if (_stepsRemaining <= 1)
        {
            var rx = (int)Math.Round(_pendingX);
            var ry = (int)Math.Round(_pendingY);
            _pendingX = 0;
            _pendingY = 0;
            _stepsRemaining = 0;
            return (rx, ry);
        }

        var sx = (int)Math.Round(_pendingX / _stepsRemaining);
        var sy = (int)Math.Round(_pendingY / _stepsRemaining);
        _pendingX -= sx;
        _pendingY -= sy;
        _stepsRemaining--;
        return (sx, sy);
    }

    private void RunLoop()
    {
        var waitMs = (int)StepIntervalMs;
        while (true)
        {
            int emitX = 0;
            int emitY = 0;
            var shouldEmit = false;

            lock (_lock)
            {
                while (!_disposed && _stepsRemaining <= 0)
                {
                    Monitor.Wait(_lock);
                }

                if (_disposed)
                {
                    return;
                }

                _ = Monitor.Wait(_lock, waitMs);
                if (_disposed)
                {
                    return;
                }

                if (_stepsRemaining > 0)
                {
                    (emitX, emitY) = PopStepLocked();
                    shouldEmit = emitX != 0 || emitY != 0;
                }
            }

            if (shouldEmit)
            {
                _emit(emitX, emitY);
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _pendingX = 0;
            _pendingY = 0;
            _stepsRemaining = 0;
            Monitor.PulseAll(_lock);
        }

        if (_worker is { IsAlive: true } && _worker != Thread.CurrentThread)
        {
            _worker.Join(100);
        }
    }
}

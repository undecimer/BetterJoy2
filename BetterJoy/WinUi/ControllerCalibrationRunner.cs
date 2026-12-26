using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using BetterJoy.Config;
using BetterJoy.Controller;
using BetterJoy.Logging;

namespace BetterJoy.WinUi;

/// <summary>
/// Motion and analog-stick calibration state machine for the Fluent UI frontend.
/// Mirrors <c>MainForm</c>'s quickselect-median calibration flow using WPF's
/// <see cref="DispatcherTimer"/>.
/// </summary>
internal sealed class ControllerCalibrationRunner
{
    public readonly List<KeyValuePair<string, short[]>> CalibrationMotionData = [];
    public readonly List<KeyValuePair<string, ushort[]>> CaliSticksData = [];

    private readonly ILogger? _logger;
    private readonly Action<string> _report;
    private readonly Action _onFinished;
    private DispatcherTimer? _timer;
    private IControllerDevice? _controller;
    private int _count;

    public bool IsRunning => _timer != null;

    public ControllerCalibrationRunner(ILogger? logger, Action<string> report, Action onFinished)
    {
        _logger = logger;
        _report = report;
        _onFinished = onFinished;
        Settings.Init(CalibrationMotionData, CaliSticksData);
    }

    public short[]? ActiveCalibrationMotionData(string serNum)
    {
        foreach (var entry in CalibrationMotionData)
        {
            if (entry.Key == serNum) return entry.Value;
        }
        return null;
    }

    public ushort[]? ActiveCaliSticksData(string serNum)
    {
        foreach (var entry in CaliSticksData)
        {
            if (entry.Key == serNum) return entry.Value;
        }
        return null;
    }

    public void Start(IControllerDevice controller)
    {
        Cancel();
        _controller = controller;

        if (controller.MotionSupported())
        {
            _count = 4;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += CountDownMotion;
            CountDownMotion(null, EventArgs.Empty);
        }
        else
        {
            _count = 4;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += CountDownSticksCenter;
            CountDownSticksCenter(null, EventArgs.Empty);
        }

        _timer.Start();
    }

    public void Cancel(bool disconnected = false)
    {
        _timer?.Stop();
        _timer = null;

        if (_controller != null)
        {
            if (disconnected)
            {
                _logger?.Log("Controller disconnected, calibration canceled.");
            }
            _controller.StopMotionCalibration(true);
            _controller.StopSticksCalibration(true);
            _controller = null;
        }

        _onFinished();
    }

    private void CountDownMotion(object? sender, EventArgs e)
    {
        var c = _controller;
        if (c == null) return;
        if (c.State != Joycon.Status.MotionDataOk)
        {
            Cancel(true);
            return;
        }

        if (_count == 0)
        {
            _timer?.Stop();
            _report("Calibrating motion...");
            c.StartMotionCalibration();
            _count = 3;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += CalcMotionData;
            _timer.Start();
        }
        else
        {
            _report($"Keep the controller flat. Motion calibration starts in {_count}s...");
            _count--;
        }
    }

    private void CalcMotionData(object? sender, EventArgs e)
    {
        var c = _controller;
        if (c == null) return;
        if (c.State != Joycon.Status.MotionDataOk)
        {
            Cancel(true);
            return;
        }

        if (_count > 0)
        {
            _count--;
            return;
        }

        _timer?.Stop();
        c.StopMotionCalibration();

        if (c.CalibrationMotionDatas.Count == 0)
        {
            _logger?.Log("No motion data received, proceeding to stick calibration.", LogLevel.Warning);
        }
        else
        {
            var motionData = GetOrInitMotionData(c.SerialOrMac);
            var rnd = new Random();
            motionData[0] = (short)Median(c.CalibrationMotionDatas.Select(d => (int)d.Gyroscope.X).ToList(), rnd.Next);
            motionData[1] = (short)Median(c.CalibrationMotionDatas.Select(d => (int)d.Gyroscope.Y).ToList(), rnd.Next);
            motionData[2] = (short)Median(c.CalibrationMotionDatas.Select(d => (int)d.Gyroscope.Z).ToList(), rnd.Next);
            motionData[3] = (short)Median(c.CalibrationMotionDatas.Select(d => (int)d.Accelerometer.X).ToList(), rnd.Next);
            motionData[4] = (short)Median(c.CalibrationMotionDatas.Select(d => (int)d.Accelerometer.Y).ToList(), rnd.Next);
            motionData[5] = (short)Median(c.CalibrationMotionDatas.Select(d => (int)d.Accelerometer.Z).ToList(), rnd.Next);

            Settings.SaveCalibrationMotionData(CalibrationMotionData);
            c.GetActiveMotionData();
            _report("Motion calibration completed.");
        }

        c.StopMotionCalibration(true);
        c.StopSticksCalibration(true);

        _count = 5;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += CountDownSticksCenter;
        CountDownSticksCenter(null, EventArgs.Empty);
        _timer.Start();
    }

    private void CountDownSticksCenter(object? sender, EventArgs e)
    {
        var c = _controller;
        if (c == null) return;
        if (c.State != Joycon.Status.MotionDataOk)
        {
            Cancel(true);
            return;
        }

        if (_count == 0)
        {
            _timer?.Stop();
            c.StartSticksCalibration();
            _report("Calibrating sticks center position...");
            _count = 3;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += CalcSticksCenterData;
            _timer.Start();
        }
        else
        {
            _report($"Keep sticks centered. Center calibration starts in {_count}s...");
            _count--;
        }
    }

    private void CalcSticksCenterData(object? sender, EventArgs e)
    {
        var c = _controller;
        if (c == null) return;
        if (c.State != Joycon.Status.MotionDataOk)
        {
            Cancel(true);
            return;
        }

        if (_count > 0)
        {
            _count--;
            return;
        }

        _timer?.Stop();
        c.StopSticksCalibration();

        if (c.CalibrationStickDatas.Count == 0)
        {
            _logger?.Log("No stick positions received, calibration canceled.", LogLevel.Warning);
            Cancel();
            return;
        }

        var stickData = GetOrInitStickData(c.SerialOrMac);
        var rnd = new Random();
        stickData[2] = (ushort)Math.Round(Median(c.CalibrationStickDatas.Select(d => (int)d.Stick1.X).ToList(), rnd.Next));
        stickData[3] = (ushort)Math.Round(Median(c.CalibrationStickDatas.Select(d => (int)d.Stick1.Y).ToList(), rnd.Next));
        stickData[8] = (ushort)Math.Round(Median(c.CalibrationStickDatas.Select(d => (int)d.Stick2.X).ToList(), rnd.Next));
        stickData[9] = (ushort)Math.Round(Median(c.CalibrationStickDatas.Select(d => (int)d.Stick2.Y).ToList(), rnd.Next));

        c.StopSticksCalibration(true);
        _report("Stick center calibration completed.");

        _count = 5;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += CountDownSticksMinMax;
        CountDownSticksMinMax(null, EventArgs.Empty);
        _timer.Start();
    }

    private void CountDownSticksMinMax(object? sender, EventArgs e)
    {
        var c = _controller;
        if (c == null) return;
        if (c.State != Joycon.Status.MotionDataOk)
        {
            Cancel(true);
            return;
        }

        if (_count == 0)
        {
            _timer?.Stop();
            c.StartSticksCalibration();
            _report("Move both sticks in a full circle...");
            _count = 5;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += CalcSticksMinMaxData;
            _timer.Start();
        }
        else
        {
            _report($"Move sticks in a circle in {_count}s...");
            _count--;
        }
    }

    private void CalcSticksMinMaxData(object? sender, EventArgs e)
    {
        var c = _controller;
        if (c == null) return;
        if (c.State != Joycon.Status.MotionDataOk)
        {
            Cancel(true);
            return;
        }

        if (_count > 0)
        {
            _count--;
            return;
        }

        _timer?.Stop();
        c.StopSticksCalibration();

        if (c.CalibrationStickDatas.Count == 0)
        {
            _logger?.Log("No stick positions received, calibration canceled.", LogLevel.Warning);
            Cancel();
            return;
        }

        var stickData = GetOrInitStickData(c.SerialOrMac);
        var x1 = c.CalibrationStickDatas.Select(d => d.Stick1.X).ToList();
        var y1 = c.CalibrationStickDatas.Select(d => d.Stick1.Y).ToList();
        var x2 = c.CalibrationStickDatas.Select(d => d.Stick2.X).ToList();
        var y2 = c.CalibrationStickDatas.Select(d => d.Stick2.Y).ToList();

        stickData[0] = (ushort)Math.Abs(x1.Max() - stickData[2]);
        stickData[1] = (ushort)Math.Abs(y1.Max() - stickData[3]);
        stickData[4] = (ushort)Math.Abs(stickData[2] - x1.Min());
        stickData[5] = (ushort)Math.Abs(stickData[3] - y1.Min());

        stickData[6] = (ushort)Math.Abs(x2.Max() - stickData[8]);
        stickData[7] = (ushort)Math.Abs(y2.Max() - stickData[9]);
        stickData[10] = (ushort)Math.Abs(stickData[8] - x2.Min());
        stickData[11] = (ushort)Math.Abs(stickData[9] - y2.Min());

        Settings.SaveCaliSticksData(CaliSticksData);
        c.GetActiveSticksData();
        _report("Calibration finished and saved.");
        Cancel();
    }

    private short[] GetOrInitMotionData(string serNum)
    {
        var existing = ActiveCalibrationMotionData(serNum);
        if (existing != null) return existing;
        var arr = new short[6];
        CalibrationMotionData.Add(new KeyValuePair<string, short[]>(serNum, arr));
        return arr;
    }

    private ushort[] GetOrInitStickData(string serNum)
    {
        var existing = ActiveCaliSticksData(serNum);
        if (existing != null) return existing;
        var arr = new ushort[12];
        CaliSticksData.Add(new KeyValuePair<string, ushort[]>(serNum, arr));
        return arr;
    }

    private static double Median(List<int> list, Func<int, int> pivotFn)
    {
        if (list.Count == 0) return 0;
        var mid = list.Count / 2;
        return list.Count % 2 == 1
            ? Quickselect(list, mid, pivotFn)
            : 0.5 * (Quickselect(list, mid - 1, pivotFn) + Quickselect(list, mid, pivotFn));
    }

    private static int Quickselect(List<int> list, int k, Func<int, int> pivotFn)
    {
        if (list.Count == 1 && k == 0) return list[0];
        var pivot = list[pivotFn(list.Count)];
        var lows = list.Where(x => x < pivot).ToList();
        var highs = list.Where(x => x > pivot).ToList();
        var pivots = list.Where(x => x == pivot).ToList();
        if (k < lows.Count) return Quickselect(lows, k, pivotFn);
        if (k < lows.Count + pivots.Count) return pivots[0];
        return Quickselect(highs, k - lows.Count - pivots.Count, pivotFn);
    }
}

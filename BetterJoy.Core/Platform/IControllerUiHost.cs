using BetterJoy.Controller;
using BetterJoy.Hardware.SubCommand;

namespace BetterJoy.Platform;

/// <summary>
/// UI/host callback contract implemented by Windows WinForms MainForm,
/// Linux headless daemon, or the cross-platform Avalonia GUI.
/// </summary>
public interface IControllerUiHost
{
    bool AllowCalibration { get; }

    short[]? ActiveCalibrationMotionData(string serNum);
    ushort[]? ActiveCaliSticksData(string serNum);

    void AddController(IControllerDevice controller);
    void RemoveController(IControllerDevice controller);
    void JoinJoycon(IControllerDevice controller, IControllerDevice other);
    void SplitJoycon(IControllerDevice controller, IControllerDevice other);

    void SetBatteryColor(IControllerDevice controller, BatteryLevel batteryLevel);
    void SetCharging(IControllerDevice controller, bool charging);
    void SetHeadsetConnected(IControllerDevice controller, bool connected) { }
    void Tooltip(string msg);
}

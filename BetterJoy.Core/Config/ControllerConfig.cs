using BetterJoy.Controller.Mapping;
using BetterJoy.Logging;
using System;
using static BetterJoy.Controller.Joycon;

namespace BetterJoy.Config;

public class ControllerConfig : Config
{
    public int LowFreq = 160;
    public int HighFreq = 320;
    public bool EnableRumble = true;
    public bool ShowAsXInput = true;
    public bool ShowAsDs4 = false;
    public string OutputMode = "";
    public ControllerOutputMode? OutputModeOverride;
    public bool EnablePro2Audio = true;
    public bool EnablePro2AudioMirror = true;
    public bool EnablePro2UsbMic = true;
    public bool AutoSwitchPro2UsbMic = true;
    public float StickLeftDeadzone = 0.15f;
    public float StickRightDeadzone = 0.15f;
    public float StickLeftRange = 0.90f;
    public float StickRightRange = 0.90f;
    public StickShape SticksShape = StickShape.Circle;
    public float[] StickLeftAntiDeadzone = [0.0f, 0.0f];
    public float[] StickRightAntiDeadzone = [0.0f, 0.0f];
    public float AHRSBeta = 0.05f;
    public float ShakeDelay = 200;
    public bool ShakeInputEnabled = false;
    public float ShakeSensitivity = 10;
    public bool ChangeOrientationDoubleClick = true;
    public bool DragToggle = false;
    public string ExtraGyroFeature = "none";
    public string GyroTarget = "p1";
    public string? GyroModeOverride;
    public bool EnableJoycon2OpticalMouse = true;
    public bool? OpticalMouseOverride;
    public int GyroAnalogSensitivity = 400;
    public bool GyroAnalogSliders = false;
    public bool GyroHoldToggle = true;
    public bool GyroLeftHanded = false;
    public int[] GyroMouseSensitivity = [1200, 800];
    public float GyroStickReduction = 1.5f;
    public float[] GyroStickSensitivity = [40.0f, 10.0f];
    public bool HomeLongPowerOff = true;
    public bool HomeLEDOn = true;
    public long PowerOffInactivityMins = -1;
    public bool SwapAB = false;
    public bool SwapXY = false;
    public bool UseFilteredMotion = true;
    public DebugType DebugType = DebugType.None;
    public Orientation DoNotRejoin = Orientation.None;
    public bool AutoPowerOff = false;
    public bool AllowCalibration = true;
    public string CloseBehavior = "ask";
    public string Language = "auto";

    public ControllerConfig(ILogger? logger) : base(logger) { }

    public ControllerConfig(ControllerConfig config) : base(config._logger)
    {
        LowFreq = config.LowFreq;
        HighFreq = config.HighFreq;
        EnableRumble = config.EnableRumble;
        ShowAsXInput = config.ShowAsXInput;
        ShowAsDs4 = config.ShowAsDs4;
        OutputMode = config.OutputMode;
        OutputModeOverride = config.OutputModeOverride;
        EnablePro2Audio = config.EnablePro2Audio;
        EnablePro2AudioMirror = config.EnablePro2AudioMirror;
        EnablePro2UsbMic = config.EnablePro2UsbMic;
        AutoSwitchPro2UsbMic = config.AutoSwitchPro2UsbMic;
        StickLeftDeadzone = config.StickLeftDeadzone;
        StickRightDeadzone = config.StickRightDeadzone;
        StickLeftRange = config.StickLeftRange;
        StickRightRange = config.StickRightRange;
        SticksShape = config.SticksShape;
        Array.Copy(config.StickLeftAntiDeadzone, StickLeftAntiDeadzone, StickLeftAntiDeadzone.Length);
        Array.Copy(config.StickRightAntiDeadzone, StickRightAntiDeadzone, StickRightAntiDeadzone.Length);
        AHRSBeta = config.AHRSBeta;
        ShakeDelay = config.ShakeDelay;
        ShakeInputEnabled = config.ShakeInputEnabled;
        ShakeSensitivity = config.ShakeSensitivity;
        ChangeOrientationDoubleClick = config.ChangeOrientationDoubleClick;
        DragToggle = config.DragToggle;
        ExtraGyroFeature = config.ExtraGyroFeature;
        GyroTarget = config.GyroTarget;
        GyroModeOverride = config.GyroModeOverride;
        EnableJoycon2OpticalMouse = config.EnableJoycon2OpticalMouse;
        OpticalMouseOverride = config.OpticalMouseOverride;
        GyroAnalogSensitivity = config.GyroAnalogSensitivity;
        GyroAnalogSliders = config.GyroAnalogSliders;
        GyroHoldToggle = config.GyroHoldToggle;
        GyroLeftHanded = config.GyroLeftHanded;
        Array.Copy(config.GyroMouseSensitivity, GyroMouseSensitivity, GyroMouseSensitivity.Length);
        GyroStickReduction = config.GyroStickReduction;
        Array.Copy(config.GyroStickSensitivity, GyroStickSensitivity, GyroStickSensitivity.Length);
        HomeLongPowerOff = config.HomeLongPowerOff;
        HomeLEDOn = config.HomeLEDOn;
        PowerOffInactivityMins = config.PowerOffInactivityMins;
        SwapAB = config.SwapAB;
        SwapXY = config.SwapXY;
        UseFilteredMotion = config.UseFilteredMotion;
        DebugType = config.DebugType;
        DoNotRejoin = config.DoNotRejoin;
        AutoPowerOff = config.AutoPowerOff;
        AllowCalibration = config.AllowCalibration;
        CloseBehavior = config.CloseBehavior;
        Language = config.Language;
    }

    public override void Update()
    {
        TryUpdateSetting("LowFreqRumble", ref LowFreq);
        TryUpdateSetting("HighFreqRumble", ref HighFreq);
        TryUpdateSetting("EnableRumble", ref EnableRumble);
        TryUpdateSetting("ShowAsXInput", ref ShowAsXInput);
        TryUpdateSetting("ShowAsDS4", ref ShowAsDs4);
        TryUpdateSetting("OutputMode", ref OutputMode);
        TryUpdateSetting("EnablePro2Audio", ref EnablePro2Audio);
        TryUpdateSetting("Pro2AudioMirror", ref EnablePro2AudioMirror);
        TryUpdateSetting("EnablePro2UsbMic", ref EnablePro2UsbMic);
        TryUpdateSetting("AutoSwitchPro2UsbMic", ref AutoSwitchPro2UsbMic);
        TryUpdateSetting("StickLeftDeadzone", ref StickLeftDeadzone);
        TryUpdateSetting("StickRightDeadzone", ref StickRightDeadzone);
        TryUpdateSetting("StickLeftRange", ref StickLeftRange);
        TryUpdateSetting("StickRightRange", ref StickRightRange);
        TryUpdateSetting("SticksShape", ref SticksShape);
        TryUpdateSetting("StickLeftAntiDeadzone", ref StickLeftAntiDeadzone);
        TryUpdateSetting("StickRightAntiDeadzone", ref StickRightAntiDeadzone);
        TryUpdateSetting("AHRS_beta", ref AHRSBeta);
        TryUpdateSetting("ShakeInputDelay", ref ShakeDelay);
        TryUpdateSetting("EnableShakeInput", ref ShakeInputEnabled);
        TryUpdateSetting("ShakeInputSensitivity", ref ShakeSensitivity);
        TryUpdateSetting("ChangeOrientationDoubleClick", ref ChangeOrientationDoubleClick);
        TryUpdateSetting("DragToggle", ref DragToggle);
        TryUpdateSetting("GyroToJoyOrMouse", ref ExtraGyroFeature);
        TryUpdateSetting("GyroTarget", ref GyroTarget);
        TryUpdateSetting("EnableJoycon2OpticalMouse", ref EnableJoycon2OpticalMouse);
        TryUpdateSetting("GyroAnalogSensitivity", ref GyroAnalogSensitivity);
        TryUpdateSetting("GyroAnalogSliders", ref GyroAnalogSliders);
        TryUpdateSetting("GyroHoldToggle", ref GyroHoldToggle);
        TryUpdateSetting("GyroLeftHanded", ref GyroLeftHanded);
        TryUpdateSetting("GyroMouseSensitivity", ref GyroMouseSensitivity);
        TryUpdateSetting("GyroStickReduction", ref GyroStickReduction);
        TryUpdateSetting("GyroStickSensitivity", ref GyroStickSensitivity);
        TryUpdateSetting("HomeLongPowerOff", ref HomeLongPowerOff);
        TryUpdateSetting("HomeLEDOn", ref HomeLEDOn);
        TryUpdateSetting("PowerOffInactivity", ref PowerOffInactivityMins);
        TryUpdateSetting("SwapAB", ref SwapAB);
        TryUpdateSetting("SwapXY", ref SwapXY);
        TryUpdateSetting("UseFilteredIMU", ref UseFilteredMotion);
        TryUpdateSetting("DebugType", ref DebugType);
        TryUpdateSetting("DoNotRejoinJoycons", ref DoNotRejoin);
        TryUpdateSetting("AutoPowerOff", ref AutoPowerOff);
        TryUpdateSetting("AllowCalibration", ref AllowCalibration);
        TryUpdateSetting("CloseBehavior", ref CloseBehavior);
        TryUpdateSetting("Language", ref Language);
    }

    public ControllerOutputMode ResolveGlobalOutputMode()
    {
        if (ControllerOutputModeExtensions.TryParse(OutputMode, out var parsed))
        {
            return parsed;
        }

        if (ShowAsDs4 && !ShowAsXInput)
        {
            return ControllerOutputMode.DualShock4;
        }

        if (!ShowAsXInput && !ShowAsDs4)
        {
            return ControllerOutputMode.None;
        }

        return ControllerOutputMode.Xbox360;
    }

    public ControllerOutputMode EffectiveOutputMode => OutputModeOverride ?? ResolveGlobalOutputMode();
    public bool EffectiveOpticalMouseEnabled => OpticalMouseOverride ?? EnableJoycon2OpticalMouse;

    public override ControllerConfig Clone()
    {
        return new ControllerConfig(this);
    }
}

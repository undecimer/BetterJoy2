using BetterJoy.Collections;
using BetterJoy.Controller;
using BetterJoy.Controller.Switch2;
using BetterJoy.HIDApi.Exceptions;
using BetterJoy.HIDApi.Native;
using BetterJoy.Logging;
using BetterJoy.Platform;
using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace BetterJoy;

public readonly struct ControllerIdentifier
{
    public readonly string Path;
    public readonly long TimestampCreation;

    public ControllerIdentifier(IControllerDevice controller)
    {
        Path = controller.Path;
        TimestampCreation = controller.TimestampCreation;
    }
}

public class JoyconManager
{
    private const ushort VendorId = 0x57e;
    private const ushort ProductL = 0x2006;
    private const ushort ProductR = 0x2007;
    private const ushort ProductPro = 0x2009;
    private const ushort ProductSNES = 0x2017;
    private const ushort ProductNES = 0x2007;
    private const ushort ProductFamicomI = 0x2007;
    private const ushort ProductFamicomII = 0x2007;
    private const ushort ProductN64 = 0x2019;
    private const ushort ProductJoycon2R = 0x2066;
    private const ushort ProductJoycon2L = 0x2067;
    private const ushort ProductPro2 = 0x2069;
    private const ushort ProductGameCubeNso = 0x2073;

    private readonly ILogger? _logger;
    private readonly IControllerUiHost _form;

    [MemberNotNullWhen(returnValue: true,
        nameof(_ctsDevicesNotifications),
        nameof(_devicesNotificationTask))]
    public bool Running { get; private set; } = false;
    private CancellationTokenSource? _ctsDevicesNotifications;

    public ConcurrentList<IControllerDevice> Controllers { get; } = []; // connected controllers

    private readonly Channel<DeviceNotification> _channelDeviceNotifications;
    private Task? _devicesNotificationTask;

    private readonly Lock _joinOrSplitJoyconLock = new();

    private class DeviceNotification
    {
        public enum Type
        {
            Unknown,
            Connected,
            Disconnected,
            ForceDisconnected,
            Errored,
            VirtualControllerErrored
        }

        public readonly Type Notification;
        public readonly object Data;

        public DeviceNotification(Type notification, object data) // data must be immutable
        {
            Notification = notification;
            Data = data;
        }
    }

    public JoyconManager(ILogger? logger, IControllerUiHost form)
    {
        _logger = logger;
        _form = form;

        _channelDeviceNotifications = Channel.CreateUnbounded<DeviceNotification>(
            new UnboundedChannelOptions
            {
                SingleWriter = false,
                SingleReader = true,
                AllowSynchronousContinuations = false
            }
        );
    }

    public bool Start()
    {
        if (Running)
        {
            return true;
        }

        try
        {
            HIDApi.Manager.Init();

            HIDApi.Manager.DeviceNotificationReceived += OnDeviceNotification;
            HIDApi.Manager.StartDeviceNotifications();
        }
        catch (BadImageFormatException e)
        {
            _logger?.Log("Invalid hidapi.dll. (32 bits VS 64 bits)", e);
            return false;
        }
        catch (HIDApiInitFailedException e)
        {
            _logger?.Log("Could not initialize hidapi.", e);
            return false;
        }
        catch (HIDApiCallbackFailedException e)
        {
            _logger?.Log("Could not register hidapi callback.", e);
            HIDApi.Manager.Exit();
            return false;
        }

        _ctsDevicesNotifications = new CancellationTokenSource();
        _devicesNotificationTask = Task.Run(
            async () =>
            {
                try
                {
                    await ProcessDevicesNotifications(_ctsDevicesNotifications.Token);
                    _logger?.Log("Task devices notification finished.", LogLevel.Debug);
                }
                catch (OperationCanceledException) when (_ctsDevicesNotifications.IsCancellationRequested)
                {
                    _logger?.Log("Task devices notification canceled.", LogLevel.Debug);
                }
                catch (Exception e)
                {
                    _logger?.Log("Task devices notification error.", e);
                    throw;
                }
            }
        );
        _logger?.Log("Task devices notification started.", LogLevel.Debug);

        Running = true;
        return true;
    }

    private void OnDeviceNotification(object? sender, HIDApi.DeviceNotificationEventArgs e)
    {
        var notification = DeviceNotification.Type.Unknown;
        switch (e.DeviceEvent)
        {
            case HotplugEvent.DeviceArrived:
                notification = DeviceNotification.Type.Connected;
                break;
            case HotplugEvent.DeviceLeft:
                notification = DeviceNotification.Type.Disconnected;
                break;
        }

        var job = new DeviceNotification(notification, e.DeviceInfo);

        while (!_channelDeviceNotifications.Writer.TryWrite(job)) { }
    }

    private async Task ProcessDevicesNotifications(CancellationToken token)
    {
        var channelReader = _channelDeviceNotifications.Reader;

        while (await channelReader.WaitToReadAsync(token))
        {
            while (channelReader.TryRead(out var job))
            {
                token.ThrowIfCancellationRequested();

                switch (job.Notification)
                {
                    case DeviceNotification.Type.Connected:
                    {
                        var deviceInfos = (DeviceInfo)job.Data;
                        OnDeviceConnected(deviceInfos);
                        break;
                    }
                    case DeviceNotification.Type.Disconnected:
                    {
                        var deviceInfos = (DeviceInfo)job.Data;
                        OnDeviceDisconnected(deviceInfos);
                        break;
                    }
                    case DeviceNotification.Type.ForceDisconnected:
                    {
                        var deviceIdentifier = (ControllerIdentifier)job.Data;
                        OnDeviceDisconnected(deviceIdentifier);
                        break;
                    }
                    case DeviceNotification.Type.Errored:
                    {
                        var deviceIdentifier = (ControllerIdentifier)job.Data;
                        OnDeviceErrored(deviceIdentifier);
                        break;
                    }
                    case DeviceNotification.Type.VirtualControllerErrored:
                    {
                        var deviceIdentifier = (ControllerIdentifier)job.Data;
                        OnVirtualControllerErrored(deviceIdentifier);
                        break;
                    }
                }
            }
        }
    }

    private void OnDeviceConnected(DeviceInfo info)
    {
        if (RuntimeContext.VirtualDeviceFilter?.Invoke(info) == true)
        {
            return;
        }

        if (GetControllerByPath(info.Path) != null)
        {
            return;
        }

        // Don't need to put NES or Famicom here because they are the same as the right Joycon
        bool validController = info is
        {
            VendorId: VendorId,
            ProductId: ProductL or ProductR or ProductPro or ProductSNES or ProductN64
                or ProductJoycon2R or ProductJoycon2L or ProductPro2 or ProductGameCubeNso
        };

        ThirdPartyControllerEntry? thirdParty = null;

        // Check if it's a custom controller
        foreach (var currentThirdparty in RuntimeContext.ThirdpartyCons)
        {
            if (info.VendorId == currentThirdparty.VendorId &&
                info.ProductId == currentThirdparty.ProductId &&
                info.SerialNumber == currentThirdparty.SerialNumber &&
                info.ManufacturerString == currentThirdparty.Manufacturer &&
                info.ProductString == currentThirdparty.Product)
            {
                validController = true;
                thirdParty = currentThirdparty;
                break;
            }
        }

        if (!validController)
        {
            return;
        }

        Joycon.ControllerType type;

        if (thirdParty == null)
        {
            switch (info.ProductId)
            {
                case ProductL:
                    type = Joycon.ControllerType.JoyconLeft;
                    break;
                case ProductR:
                    type = Joycon.ControllerType.JoyconRight;
                    break;
                case ProductPro:
                    type = Joycon.ControllerType.Pro;
                    break;
                case ProductSNES:
                    type = Joycon.ControllerType.SNES;
                    break;
                case ProductN64:
                    type = Joycon.ControllerType.N64;
                    break;
                case ProductJoycon2R:
                    type = Joycon.ControllerType.Joycon2Right;
                    break;
                case ProductJoycon2L:
                    type = Joycon.ControllerType.Joycon2Left;
                    break;
                case ProductPro2:
                    type = Joycon.ControllerType.Pro2;
                    break;
                case ProductGameCubeNso:
                    type = Joycon.ControllerType.GameCubeNSO;
                    break;
                default:
                    _logger?.Log($"Invalid product ID: {info.ProductId}.", LogLevel.Error);
                    return;
            }
        }
        else
        {
            if (!Enum.IsDefined(typeof(Joycon.ControllerType), thirdParty.Type))
            {
                _logger?.Log($"Invalid third-party controller type: {thirdParty.Type}.", LogLevel.Error);
                return;
            }

            type = (Joycon.ControllerType)thirdParty.Type;
        }

        var isUSB = info.BusType == BusType.USB;

        if (Ns2Protocol.IsSwitch2Type(type))
        {
            _logger?.Log(
                $"Switch 2 HID enum: if={info.InterfaceNumber} usage={info.UsagePage:X4}/{info.Usage:X4} " +
                $"bus={info.BusType} serial={info.SerialNumber ?? "-"} path={info.Path}");

            // Switch 2 over HID is only real on a wired link: a BLE-connected
            // pad also appears in hidapi as a Bluetooth HID node ("IG_XX" in the
            // path; hidapi's BusType misreports it as USB on Win11), and USB
            // pads expose extra interfaces/collections that report a gamepad
            // usage. USB + interface 0 is the only real instance.
            if (!isUSB || info.InterfaceNumber > 0 || info.Path.Contains("&IG_"))
            {
                return;
            }

            // Same physical pad enumerates several HID nodes — keep the first.
            if (!string.IsNullOrEmpty(info.SerialNumber) && Controllers.Any(
                c => Ns2Protocol.IsSwitch2Type(c.Type) && c.SerialNumber == info.SerialNumber))
            {
                return;
            }
        }

        OnDeviceConnected(info.Path, info.SerialNumber ?? "", info.ProductId, type, isUSB, thirdParty != null);
    }

    private void OnDeviceConnected(string path, string serial, ushort productId, Joycon.ControllerType type, bool isUSB, bool isThirdparty, bool reconnect = false)
    {
        var device = HIDApi.Device.OpenPath(path);
        if (!device.IsValid && !OperatingSystem.IsWindows())
        {
            // Give udev/systemd-logind a moment to finish applying uaccess ACLs on Linux hotplug.
            for (var attempt = 0; attempt < 4 && !device.IsValid; attempt++)
            {
                Thread.Sleep(200);
                device = HIDApi.Device.OpenPath(path);
            }
        }
        if (!device.IsValid)
        {
            // don't show an error message when the controller was dropped without hidapi callback notification (after standby for example)
            if (!reconnect)
            {
                _logger?.Log($"Unable to open device: {HIDApi.Manager.GetError()}.", LogLevel.Error);
            }

            return;
        }

        var index = GetControllerIndex(type);
        var name = Joycon.GetControllerName(type);
        _logger?.Log($"[P{index + 1}] {name} connected.");

        // Add controller to block-list for HidHide / evdev grab
        RuntimeContext.DeviceHider.HideDevice(device, path);

        IControllerDevice controller;

        if (Ns2Protocol.IsSwitch2Type(type))
        {
            controller = new Switch2Device(
                _logger,
                _form,
                RuntimeContext.Switch2Platform.CreateUsbTransport(device, productId, _logger),
                path,
                serial,
                isUSB,
                index,
                type
            );
        }
        else
        {
            controller = new Joycon(
                _logger,
                _form,
                device,
                path,
                serial,
                isUSB,
                index,
                type,
                isThirdparty
            );
        }

        RegisterController(controller);
    }

    /// <summary>
    /// Attaches a controller and registers it: list membership, UI, auto-join,
    /// calibration, virtual controller and report loop. Shared by Switch 1 and
    /// Switch 2 devices on any transport.
    /// </summary>
    public bool RegisterController(IControllerDevice controller)
    {
        controller.StateChanged += OnControllerStateChanged;

        // Connect device straight away
        var attached = false;
        try
        {
            controller.Attach();
            attached = true;
        }
        catch (Exception e)
        {
            _logger?.Log($"[P{controller.PadId + 1}] Could not connect.", e);
            if (controller.Path.StartsWith("ble://", StringComparison.OrdinalIgnoreCase) ||
                controller.Path.StartsWith("usb://", StringComparison.OrdinalIgnoreCase))
            {
                controller.StateChanged -= OnControllerStateChanged;
                try { controller.Detach(); } catch { }
                return false;
            }
            return false;
        }
        finally
        {
            if (attached ||
                (!controller.Path.StartsWith("ble://", StringComparison.OrdinalIgnoreCase) &&
                 !controller.Path.StartsWith("usb://", StringComparison.OrdinalIgnoreCase)))
            {
                Controllers.Add(controller);
            }
        }

        _form.AddController(controller);
        RefreshAllPlayerLeds();

        // attempt to auto join-up joycons on connection
        var doNotRejoin = controller.Config.DoNotRejoin;
        if (doNotRejoin != Joycon.Orientation.Horizontal)
        {
            bool joinSelf = doNotRejoin != Joycon.Orientation.None;
            if (JoinJoycon(controller, joinSelf))
            {
                _form.JoinJoycon(controller, controller.Other!);
            }
        }

        controller.SetCalibration(_form.AllowCalibration);

        if (!controller.IsJoined || controller.IsLeft)
        {
            try
            {
                controller.ConnectViGEm();
            }
            catch (Exception e)
            {
                _logger?.Log("Could not connect the virtual controller. Retrying...", e);

                ReconnectVirtualControllerDelayed(controller);
            }
        }

        controller.Begin();
        return true;
    }

    public int GetControllerPadId(Joycon.ControllerType type) => GetControllerIndex(type);

    private void OnDeviceDisconnected(DeviceInfo info)
    {
        var controller = GetControllerByPath(info.Path);

        OnDeviceDisconnected(controller);
    }

    private void OnDeviceDisconnected(IControllerDevice? controller)
    {
        if (controller == null)
        {
            return;
        }

        Joycon.Status oldState = controller.State;
        controller.StateChanged -= OnControllerStateChanged;

        if (controller.IsDeviceReady)
        {
            // change the controller state to avoid trying to send command to it
            controller.Drop(false, false);
        }

        controller.Detach();
        RuntimeContext.DeviceHider.UnhideDevice(controller.Path);

        var otherController = controller.Other;

        if (otherController != null && otherController != controller)
        {
            otherController.Other = null; // The other of the other is the joycon itself
            otherController.RequestSetLEDByPadID();

            try
            {
                otherController.ConnectViGEm();
            }
            catch (Exception e)
            {
                _logger?.Log("Could not connect the virtual controller for the unjoined joycon. Retrying...", e);

                ReconnectVirtualControllerDelayed(otherController);
            }
        }

        if (Controllers.Remove(controller) &&
            oldState > Joycon.Status.AttachError)
        {
            _form.RemoveController(controller);
            RefreshAllPlayerLeds();
        }

        var name = controller.GetControllerName();
        _logger?.Log($"[P{controller.PadId + 1}] {name} disconnected.");
    }

    private void OnDeviceDisconnected(ControllerIdentifier deviceIdentifier)
    {
        IControllerDevice? controller = GetControllerByPath(deviceIdentifier.Path);
        if (controller == null ||
            controller.TimestampCreation != deviceIdentifier.TimestampCreation)
        {
            return;
        }

        if (controller.IsDeviceReady)
        {
            // device not dropped anymore (after a reset or a reconnection from the system)
            return;
        }

        OnDeviceDisconnected(controller);
    }

    private void OnDeviceErrored(ControllerIdentifier deviceIdentifier)
    {
        IControllerDevice? controller = GetControllerByPath(deviceIdentifier.Path);
        if (controller == null ||
            controller.TimestampCreation != deviceIdentifier.TimestampCreation)
        {
            return;
        }

        if (controller.IsDeviceReady)
        {
            // device not in error anymore (after a reset or a reconnection from the system)
            return;
        }

        OnDeviceDisconnected(controller);
        OnDeviceConnected(controller.Path, controller.SerialNumber, Ns2Protocol.PidForControllerType(controller.Type), controller.Type, controller.IsUSB, controller.IsThirdParty, true);
    }

    private void OnVirtualControllerErrored(ControllerIdentifier deviceIdentifier)
    {
        IControllerDevice? controller = GetControllerByPath(deviceIdentifier.Path);
        if (controller == null ||
            controller.TimestampCreation != deviceIdentifier.TimestampCreation)
        {
            return;
        }

        if (!controller.IsDeviceReady ||
            (controller.IsJoined && !controller.IsLeft) ||
            controller.IsViGEmSetup())
        {
            return;
        }

        try
        {
            controller.ConnectViGEm();
            _logger?.Log($"[P{controller.PadId + 1}] Virtual controller reconnected.");
        }
        catch (Exception e)
        {
            _logger?.Log($"[P{controller.PadId + 1}] Could not reconnect the virtual controller. Retrying...", e);

            ReconnectVirtualControllerDelayed(controller);
        }
    }

    private void ReconnectVirtualControllerDelayed(IControllerDevice controller, int delayMs = 2000)
    {
        Task.Delay(delayMs).ContinueWith(_ => ReconnectVirtualController(controller));
    }

    private void ReconnectVirtualController(IControllerDevice controller)
    {
        var writer = _channelDeviceNotifications.Writer;
        var identifier = new ControllerIdentifier(controller);
        var notification = new DeviceNotification(DeviceNotification.Type.VirtualControllerErrored, identifier);
        while (!writer.TryWrite(notification)) { }
    }

    private void OnControllerStateChanged(object? sender, Joycon.StateChangedEventArgs e)
    {
        if (sender is not IControllerDevice controller ||
            _ctsDevicesNotifications is not { IsCancellationRequested: false })
        {
            return;
        }

        switch (e.State)
        {
            case Joycon.Status.AttachError:
            case Joycon.Status.Errored:
                ReconnectControllerDelayed(controller);
                break;
            case Joycon.Status.Dropped:
                DisconnectController(controller);
                break;
        }
    }

    private void ReconnectControllerDelayed(IControllerDevice controller, int delayMs = 2000)
    {
        Task.Delay(delayMs).ContinueWith(_ => ReconnectController(controller));
    }

    private void ReconnectController(IControllerDevice controller)
    {
        var writer = _channelDeviceNotifications.Writer;
        var identifier = new ControllerIdentifier(controller);
        var notification = new DeviceNotification(DeviceNotification.Type.Errored, identifier);
        while (!writer.TryWrite(notification)) { }
    }

    private void DisconnectController(IControllerDevice controller)
    {
        var writer = _channelDeviceNotifications.Writer;
        var identifier = new ControllerIdentifier(controller);
        var notification = new DeviceNotification(DeviceNotification.Type.ForceDisconnected, identifier);
        while (!writer.TryWrite(notification)) { }
    }

    private static Joycon.ControllerType PairType(Joycon.ControllerType type)
    {
        return type switch
        {
            Joycon.ControllerType.JoyconLeft => Joycon.ControllerType.JoyconRight,
            Joycon.ControllerType.Joycon2Left => Joycon.ControllerType.Joycon2Right,
            Joycon.ControllerType.JoyconRight => Joycon.ControllerType.JoyconLeft,
            Joycon.ControllerType.Joycon2Right => Joycon.ControllerType.Joycon2Left,
            _ => type
        };
    }

    private int GetControllerIndex(Joycon.ControllerType type)
    {
        const int NbControllersMax = 8;
        var controllers = Controllers.OrderBy(c => c.PadId);

        // Get the ID next to a matching joycon that is not joined if possible
        if (Ns2Protocol.IsLeftJoyconType(type))
        {
            var rightJoycons = controllers.Where(c => c.Type == PairType(type) && !c.IsJoined);
            foreach (var joycon in rightJoycons)
            {
                if (joycon.PadId < 1)
                {
                    continue;
                }

                if (joycon.PadId > NbControllersMax - 1)
                {
                    break;
                }

                var isIdTaken = controllers.Any(c => c.PadId == joycon.PadId - 1);
                if (!isIdTaken)
                {
                    return joycon.PadId - 1;
                }
            }
        }
        else if (Ns2Protocol.IsRightJoyconType(type))
        {
            var leftJoycons = controllers.Where(c => c.Type == PairType(type) && !c.IsJoined);
            foreach (var joycon in leftJoycons)
            {
                if (joycon.PadId >= NbControllersMax - 1)
                {
                    break;
                }

                var isIdTaken = controllers.Any(c => c.PadId == joycon.PadId + 1);
                if (!isIdTaken)
                {
                    return joycon.PadId + 1;
                }
            }
        }

        int freeId = 0;
        int firstFreeId = -1;

        while (true)
        {
            var isIdTaken = controllers.Any(c => c.PadId == freeId);

            // Free ID found, force joycons left/right to be next to each others in the same order if possible
            if (!isIdTaken)
            {
                if (firstFreeId == -1)
                {
                    firstFreeId = freeId;
                }

                var isValid = true;
                var prevController = controllers.FirstOrDefault(c => c.PadId == freeId - 1);
                var nextController = controllers.FirstOrDefault(c => c.PadId == freeId + 1);

                if (Ns2Protocol.IsLeftJoyconType(type))
                {
                    var pairType = PairType(type);
                    if (// Permit filling after a disconnect when using many controllers in the case : Left Joycon - empty - Right Joycon
                        (prevController != null && prevController.Type == type &&
                         (nextController == null || nextController.Type != pairType || nextController.IsJoined)) ||
                        (nextController != null && (nextController.Type != pairType || nextController.IsJoined)))
                    {
                        isValid = false;
                    }
                }
                else if (Ns2Protocol.IsRightJoyconType(type))
                {
                    var pairType = PairType(type);
                    if (freeId < 1 ||
                        // Permit filling after a disconnect when using many controllers in the case : Left Joycon - empty - Right Joycon
                        (nextController != null && nextController.Type == type &&
                         (prevController == null || prevController.Type != pairType || prevController.IsJoined)) ||
                        (prevController != null && (prevController.Type != pairType || prevController.IsJoined)))
                    {
                        isValid = false;
                    }
                }
                else
                {
                    if ((prevController != null && Ns2Protocol.IsLeftJoyconType(prevController.Type) && !prevController.IsJoined) ||
                        (nextController != null && Ns2Protocol.IsRightJoyconType(nextController.Type) && !nextController.IsJoined))
                    {
                        isValid = false;
                    }
                }

                if (isValid)
                {
                    return freeId;
                }

                // Fill a free spot even if it doesn't meet the rule of having a left and right joycon next to each others
                if (freeId >= NbControllersMax && firstFreeId != -1 && firstFreeId < NbControllersMax)
                {
                    return firstFreeId;
                }
            }

            ++freeId;
        }
    }

    private IControllerDevice? GetControllerByPath(string path)
    {
        foreach (var controller in Controllers)
        {
            if (controller.Path == path)
            {
                return controller;
            }
        }

        return null;
    }

    public async Task Stop()
    {
        if (!Running)
        {
            return;
        }

        Running = false;

        _ctsDevicesNotifications.Cancel();

        try
        {
            HIDApi.Manager.StopDeviceNotifications();
        }
        catch (HIDApiCallbackFailedException e)
        {
            _logger?.Log("Could not deregister the device notifications callback.", e);
        }

        await _devicesNotificationTask.ConfigureAwait(false);

        foreach (var controller in Controllers)
        {
            controller.StateChanged -= OnControllerStateChanged;

            if (controller.Config.AutoPowerOff && !controller.IsUSB)
            {
                controller.RequestPowerOff();
            }
        }

        Stopwatch timeSincePowerOff = Stopwatch.StartNew();
        int timeoutPowerOff = 1800; // a bit of extra time to have 3 attempts

        foreach (var controller in Controllers)
        {
            if (controller.Config.AutoPowerOff && !controller.IsUSB)
            {
                controller.WaitPowerOff(timeoutPowerOff);

                timeoutPowerOff -= (int)timeSincePowerOff.ElapsedMilliseconds;
                if (timeoutPowerOff < 0)
                {
                    timeoutPowerOff = 0;
                }
            }

            controller.Detach();
        RuntimeContext.DeviceHider.UnhideDevice(controller.Path);
        }

        _ctsDevicesNotifications.Dispose();

        RuntimeContext.DeviceHider.UnhideAll();
        HIDApi.Manager.Exit();
    }

    private static bool TryJoinJoycon(IControllerDevice controller, IControllerDevice otherController)
    {
        if (!otherController.IsJoycon ||
            otherController.Other != null || // already associated
            controller.IsLeft == otherController.IsLeft ||
            controller == otherController ||
            // only join controllers of the same generation (Switch 1 with Switch 1, Switch 2 with Switch 2)
            controller.GetType() != otherController.GetType() ||
            otherController.State < Joycon.Status.Attached)
        {
            return false;
        }

        var leftController = controller.IsLeft ? controller : otherController;
        var rightController = controller.IsLeft ? otherController : controller;

        controller.Other = otherController;
        otherController.Other = controller;

        // Synchronize per-controller output mode across the joined Joy-Con pair (preferring Left's override if set).
        var pairOverride = leftController.OutputModeOverride ?? rightController.OutputModeOverride;
        if (leftController.OutputModeOverride != pairOverride || rightController.OutputModeOverride != pairOverride)
        {
            leftController.Config.OutputModeOverride = pairOverride;
            rightController.Config.OutputModeOverride = pairOverride;
            Config.ControllerModeStore.SetOverride(leftController.SerialOrMac, pairOverride);
            Config.ControllerModeStore.SetOverride(rightController.SerialOrMac, pairOverride);
        }

        controller.RequestSetLEDByPadID();
        otherController.RequestSetLEDByPadID();

        rightController.DisconnectViGEm();
        try
        {
            leftController.ConnectViGEm();
        }
        catch
        {
            // Retry mechanism handles transient virtual pad errors
        }

        return true;
    }

    public bool JoinJoycon(IControllerDevice controller, bool joinSelf = false)
    {
        if (!controller.IsJoycon)
        {
            return false;
        }

        lock (_joinOrSplitJoyconLock)
        {
            if (controller.Other != null)
            {
                return false;
            }

            if (joinSelf)
            {
                // hacky; implement check in Joycon.cs to account for this
                controller.Other = controller;

                return true;
            }

            // Join joycon with one next to it if possible
            {
                var otherPadId = controller.IsLeft ? controller.PadId + 1 : controller.PadId - 1;
                var otherController = Controllers.FirstOrDefault(c => c.PadId == otherPadId);

                if (otherController != null)
                {
                    if (TryJoinJoycon(controller, otherController))
                    {
                        RefreshAllPlayerLeds();
                        return true;
                    }
                }
            }

            foreach (var otherController in Controllers.OrderBy(c => c.PadId))
            {
                if (!TryJoinJoycon(controller, otherController))
                {
                    continue;
                }

                RefreshAllPlayerLeds();
                return true;
            }
        }

        return false;
    }

    public bool SplitJoycon(IControllerDevice controller, bool keep = true)
    {
        if (!controller.IsJoycon)
        {
            return false;
        }

        lock (_joinOrSplitJoyconLock)
        {
            var otherController = controller.Other;

            if (otherController == null)
            {
                return false;
            }

            // Reenable vigem for the joined controller
            try
            {
                if (keep)
                {
                    controller.ConnectViGEm();
                }
                otherController.ConnectViGEm();
            }
            catch (Exception e)
            {
                _logger?.Log("Could not connect the virtual controller for the split joycon. Retrying...", e);

                if (keep && !controller.IsViGEmSetup())
                {
                    ReconnectVirtualControllerDelayed(controller);
                }

                if (controller != otherController &&
                    !otherController.IsViGEmSetup())
                {
                    ReconnectVirtualControllerDelayed(otherController);
                }
            }

            controller.Other = null;
            otherController.Other = null;

            controller.RequestSetLEDByPadID();
            otherController.RequestSetLEDByPadID();
            RefreshAllPlayerLeds();
        }

        return true;
    }

    public bool JoinOrSplitJoycon(IControllerDevice controller)
    {
        bool change = false;

        lock (_joinOrSplitJoyconLock)
        {
            if (controller.Other == null)
            {
                int nbJoycons = Controllers.Count(j => j.IsJoycon);

                // when we want to have a single joycon in vertical mode
                bool joinSelf = nbJoycons == 1 || controller.Config.DoNotRejoin != Joycon.Orientation.None;

                if (JoinJoycon(controller, joinSelf))
                {
                    _form.JoinJoycon(controller, controller.Other!);
                    change = true;
                }
            }
            else
            {
                IControllerDevice other = controller.Other;

                if (SplitJoycon(controller))
                {
                    _form.SplitJoycon(controller, other);
                    change = true;
                }
            }
        }

        return change;
    }

    public void ChangeControllerSettings(
        bool forceActiveGyro = false,
        bool toggleSwapAB = false,
        bool toggleSwapXY = false)
    {
        if (forceActiveGyro || toggleSwapAB || toggleSwapXY)
        {
            foreach (var controller in Controllers)
            {
                controller.ActiveGyro |= forceActiveGyro;
                controller.Config.SwapAB ^= toggleSwapAB;
                controller.Config.SwapXY ^= toggleSwapXY;
            }
        }
    }

    public void DisableAllGyroscopes()
    {
        foreach (var controller in Controllers)
        {
            controller.ActiveGyro = false;
        }
    }

    public int GetLogicalPlayerIndex(IControllerDevice target)
    {
        var seen = new System.Collections.Generic.HashSet<IControllerDevice>();
        var playerIndex = 0;

        foreach (var c in Controllers.OrderBy(c => c.PadId))
        {
            if (!seen.Add(c))
            {
                continue;
            }

            if (c.IsJoined && c.Other != null && c.Other != c)
            {
                seen.Add(c.Other);
                if (ReferenceEquals(c, target) || ReferenceEquals(c.Other, target))
                {
                    return playerIndex;
                }
            }
            else if (ReferenceEquals(c, target))
            {
                return playerIndex;
            }

            playerIndex++;
        }

        return target.IsJoined && target.Other != null
            ? Math.Min(target.Other.PadId, target.PadId)
            : target.PadId;
    }

    private void RefreshAllPlayerLeds()
    {
        foreach (var c in Controllers)
        {
            if (c.IsDeviceReady)
            {
                c.RequestSetLEDByPadID();
            }
        }
    }

    public void ApplyAllConfigs(bool showErrors = true)
    {
        // Snapshot so we don't hold ConcurrentList's lock while controllers
        // perform virtual gamepad connect/disconnect I/O.
        IControllerDevice[] snapshot = [.. Controllers];
        foreach (var controller in snapshot)
        {
            controller.ApplyConfig(showErrors);
            showErrors = false; // only show parsing errors once
        }
    }
}

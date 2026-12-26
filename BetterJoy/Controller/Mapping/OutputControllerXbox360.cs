using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using System;

namespace BetterJoy.Controller.Mapping;

public class OutputControllerXbox360 : IOutputControllerXbox360
{
    private readonly object _lock = new();
    private readonly IXbox360Controller? _xboxController;

    private OutputControllerXbox360InputState _currentState;

    private volatile bool _connected = false;

    public OutputControllerXbox360()
    {
        if (Program.EmClient == null)
        {
            return;
        }

        _xboxController = Program.EmClient.CreateXbox360Controller();
        Init();
    }

    public OutputControllerXbox360(ushort vendorId, ushort productId)
    {
        if (Program.EmClient == null)
        {
            return;
        }

        _xboxController = Program.EmClient.CreateXbox360Controller(vendorId, productId);
        Init();
    }

    public event Action<RumbleFeedbackEventArgs>? FeedbackReceived;

    private void Init()
    {
        if (_xboxController == null)
        {
            return;
        }

        _xboxController.FeedbackReceived += FeedbackReceivedRcv;
        _xboxController.AutoSubmitReport = false;
    }

    private void FeedbackReceivedRcv(object sender, Xbox360FeedbackReceivedEventArgs e)
    {
        FeedbackReceived?.Invoke(new RumbleFeedbackEventArgs(e.LargeMotor, e.SmallMotor, e.LedNumber));
    }

    public bool UpdateInput(OutputControllerXbox360InputState newState)
    {
        lock (_lock)
        {
            if (!_connected || _currentState.IsEqual(newState))
            {
                return false;
            }

            DoUpdateInput(newState);

            return true;
        }
    }

    public bool IsConnected()
    {
        return _connected;
    }

    public void Connect()
    {
        lock (_lock)
        {
            if (_xboxController == null || _connected)
            {
                return;
            }

            _xboxController.Connect();
            _currentState = default;
            _connected = true;
        }
    }

    public void Disconnect()
    {
        lock (_lock)
        {
            if (!_connected)
            {
                return;
            }

            _connected = false;

            try
            {
                _xboxController?.Disconnect();
            }
            catch { } // nothing we can do, might not be connected in the first place
        }
    }

    private void DoUpdateInput(OutputControllerXbox360InputState newState)
    {
        if (_xboxController == null)
        {
            return;
        }

        _xboxController.SetButtonState(Xbox360Button.LeftThumb, newState.ThumbStickLeft);
        _xboxController.SetButtonState(Xbox360Button.RightThumb, newState.ThumbStickRight);

        _xboxController.SetButtonState(Xbox360Button.Y, newState.Y);
        _xboxController.SetButtonState(Xbox360Button.X, newState.X);
        _xboxController.SetButtonState(Xbox360Button.B, newState.B);
        _xboxController.SetButtonState(Xbox360Button.A, newState.A);

        _xboxController.SetButtonState(Xbox360Button.Start, newState.Start);
        _xboxController.SetButtonState(Xbox360Button.Back, newState.Back);
        _xboxController.SetButtonState(Xbox360Button.Guide, newState.Guide);

        _xboxController.SetButtonState(Xbox360Button.Up, newState.DpadUp);
        _xboxController.SetButtonState(Xbox360Button.Right, newState.DpadRight);
        _xboxController.SetButtonState(Xbox360Button.Down, newState.DpadDown);
        _xboxController.SetButtonState(Xbox360Button.Left, newState.DpadLeft);

        _xboxController.SetButtonState(Xbox360Button.LeftShoulder, newState.ShoulderLeft);
        _xboxController.SetButtonState(Xbox360Button.RightShoulder, newState.ShoulderRight);

        _xboxController.SetAxisValue(Xbox360Axis.LeftThumbX, newState.AxisLeftX);
        _xboxController.SetAxisValue(Xbox360Axis.LeftThumbY, newState.AxisLeftY);
        _xboxController.SetAxisValue(Xbox360Axis.RightThumbX, newState.AxisRightX);
        _xboxController.SetAxisValue(Xbox360Axis.RightThumbY, newState.AxisRightY);

        _xboxController.SetSliderValue(Xbox360Slider.LeftTrigger, newState.TriggerLeft);
        _xboxController.SetSliderValue(Xbox360Slider.RightTrigger, newState.TriggerRight);

        _xboxController.SubmitReport();

        _currentState = newState;
    }
}

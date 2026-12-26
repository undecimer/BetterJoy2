using BetterJoy.Logging;

namespace BetterJoy.Config;

public class MainFormConfig : Config
{
    public bool AllowCalibration = true;
    public string CloseBehavior = "ask";
    public string Language = "auto";

    public MainFormConfig(ILogger? logger) : base(logger) { }

    public MainFormConfig(MainFormConfig config) : base(config._logger)
    {
        AllowCalibration = config.AllowCalibration;
        CloseBehavior = config.CloseBehavior;
        Language = config.Language;
    }

    public override void Update()
    {
        TryUpdateSetting("AllowCalibration", ref AllowCalibration);
        TryUpdateSetting("CloseBehavior", ref CloseBehavior);
        TryUpdateSetting("Language", ref Language);
    }

    public override MainFormConfig Clone()
    {
        return new MainFormConfig(this);
    }
}

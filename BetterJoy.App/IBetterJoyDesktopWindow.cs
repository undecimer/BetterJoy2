using System.Threading.Tasks;

namespace BetterJoy.App;

internal interface IBetterJoyDesktopWindow
{
    bool ForceQuit { get; set; }
    void ShutdownEngineSync();
    Task TriggerPairAsync();
}

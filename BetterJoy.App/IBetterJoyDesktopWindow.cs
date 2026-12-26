using System.Threading.Tasks;

namespace BetterJoy.App;

internal interface IBetterJoyDesktopWindow
{
    void ShutdownEngineSync();
    Task TriggerPairAsync();
}

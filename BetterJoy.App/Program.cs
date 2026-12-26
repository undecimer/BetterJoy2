using System;
using System.Runtime.CompilerServices;
using Avalonia;

namespace BetterJoy.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var frontend = UiFrontendSelector.Select(args, out var remainingArgs);
        if (frontend == UiFrontend.Adwaita)
        {
            if (TryRunAdwaita(remainingArgs))
            {
                return;
            }
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(remainingArgs);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryRunAdwaita(string[] args)
    {
        try
        {
            Adwaita.AdwaitaApp.Run(args);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or EntryPointNotFoundException)
        {
            Console.Error.WriteLine($"[BetterJoy2] Native GTK4/Libadwaita UI unavailable ({ex.GetType().Name}: {ex.Message}). Falling back to Avalonia UI.");
            return false;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions { WmClass = "betterjoy-gui" })
            .WithInterFont()
            .LogToTrace();
}

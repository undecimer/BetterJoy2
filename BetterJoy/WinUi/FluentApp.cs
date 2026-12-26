using System.Windows;
using BetterJoy.Logging;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace BetterJoy.WinUi;

/// <summary>
/// Pure-C# WPF-UI 4.2 (WinUI 3 Fluent + Mica) application host.
/// Contains zero project-level XAML so <c>dotnet publish</c> cross-compiles
/// cleanly from Linux without invoking <c>MarkupCompilePass1</c>.
/// </summary>
internal static class FluentApp
{
    public static void Run(Logger? logger)
    {
        var app = new Application
        {
            ShutdownMode = ShutdownMode.OnMainWindowClose
        };

        app.Resources.MergedDictionaries.Add(new ThemesDictionary());
        app.Resources.MergedDictionaries.Add(new ControlsDictionary());
        ApplicationThemeManager.ApplySystemTheme();

        var window = new FluentMainWindow(logger);
        Program.SetUiHost(window);
        app.Run(window);
    }
}

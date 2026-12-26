using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using BetterJoy.Localization;

namespace BetterJoy.App;

internal enum CloseDialogAction
{
    Cancel,
    MinimizeToTray,
    Quit
}

internal readonly record struct CloseDialogResult(CloseDialogAction Action, bool Remember);

internal static class AvaloniaCloseDialog
{
    public static async Task<CloseDialogResult> ShowAsync(Window owner, bool isDark = true)
    {
        var tcs = new TaskCompletionSource<CloseDialogResult>();

        var bg = Color.Parse(isDark ? "#1E222A" : "#F5F6F8");
        var fg = Color.Parse(isDark ? "#F3F4F6" : "#111827");
        var muted = Color.Parse(isDark ? "#9CA3AF" : "#4B5563");
        var border = Color.Parse(isDark ? "#323846" : "#D1D5DB");

        var dialog = new Window
        {
            Title = L.T("close_title"),
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(bg),
            Foreground = new SolidColorBrush(fg)
        };

        var rememberCheck = new CheckBox
        {
            Content = L.T("close_remember"),
            Foreground = new SolidColorBrush(fg),
            Margin = new Thickness(0, 6, 0, 14)
        };

        var cancelBtn = new Button
        {
            Content = L.T("btn_cancel"),
            Padding = new Thickness(14, 7),
            CornerRadius = new CornerRadius(6)
        };
        var trayBtn = new Button
        {
            Content = L.T("close_btn_tray"),
            Padding = new Thickness(14, 7),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.Parse("#2563EB")),
            Foreground = new SolidColorBrush(Colors.White),
            FontWeight = FontWeight.SemiBold
        };
        var quitBtn = new Button
        {
            Content = L.T("close_btn_quit"),
            Padding = new Thickness(14, 7),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.Parse("#DC2626")),
            Foreground = new SolidColorBrush(Colors.White),
            FontWeight = FontWeight.SemiBold
        };

        var decided = false;
        void Complete(CloseDialogAction action)
        {
            if (decided) return;
            decided = true;
            tcs.TrySetResult(new CloseDialogResult(action, rememberCheck.IsChecked == true));
            dialog.Close();
        }

        cancelBtn.Click += (_, _) => Complete(CloseDialogAction.Cancel);
        trayBtn.Click += (_, _) => Complete(CloseDialogAction.MinimizeToTray);
        quitBtn.Click += (_, _) => Complete(CloseDialogAction.Quit);
        dialog.Closed += (_, _) => { if (!decided) tcs.TrySetResult(new CloseDialogResult(CloseDialogAction.Cancel, false)); };

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelBtn, trayBtn, quitBtn }
        };

        dialog.Content = new Border
        {
            BorderBrush = new SolidColorBrush(border),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(20),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        Text = L.T("close_title"),
                        FontSize = 16,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = new SolidColorBrush(fg)
                    },
                    new TextBlock
                    {
                        Text = L.T("close_body"),
                        FontSize = 12.5,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = new SolidColorBrush(muted)
                    },
                    rememberCheck,
                    btnRow
                }
            }
        };

        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }
}

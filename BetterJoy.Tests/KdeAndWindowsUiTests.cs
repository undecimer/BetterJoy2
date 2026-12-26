using BetterJoy;
using BetterJoy.App.Kde;
using Xunit;

namespace BetterJoy.Tests;

public sealed class KdeAndWindowsUiTests
{
    [Fact]
    public void KdeThemePalette_ParsesBreezeDarkWithCustomAccent()
    {
        const string ini = """
            [General]
            AccentColor=233,61,88
            font=Inter,11,-1,5,400,0,0,0,0,0,0,0,0,0,0,1

            [Colors:Window]
            BackgroundNormal=30,33,36
            ForegroundNormal=245,246,247

            [Colors:View]
            BackgroundNormal=20,22,25

            [Colors:Header]
            BackgroundNormal=38,41,45
            """;

        var palette = KdeThemePalette.Parse(ini);
        Assert.True(palette.IsDark);
        Assert.Equal("Inter", palette.FontFamily);
        Assert.Equal(11, palette.FontSizePt);
        Assert.Equal("#E93D58", palette.AccentColor.ToHex());
        Assert.Equal("#1E2124", palette.WindowBg.ToHex());
        Assert.Equal("#26292D", palette.HeaderBg.ToHex());
    }

    [Fact]
    public void KdeThemePalette_ParsesBreezeLight()
    {
        const string ini = """
            [Colors:Window]
            BackgroundNormal=239,240,241
            ForegroundNormal=35,38,41

            [Colors:Selection]
            BackgroundNormal=61,174,233
            """;

        var palette = KdeThemePalette.Parse(ini);
        Assert.False(palette.IsDark);
        Assert.Equal("#EFF0F1", palette.WindowBg.ToHex());
        Assert.Equal("#3DAEE9", palette.AccentColor.ToHex());
    }

    [Fact]
    public void KdeThemePalette_EmptyInputFallsBackToBreezeDark()
    {
        var palette = KdeThemePalette.Parse(string.Empty);
        Assert.True(palette.IsDark);
        Assert.Equal(KdeThemePalette.BreezeDarkDefault.AccentColor, palette.AccentColor);
    }

    [Theory]
    [InlineData("winui", WindowsUiFrontend.WinUiFluent)]
    [InlineData("fluent", WindowsUiFrontend.WinUiFluent)]
    [InlineData("mica", WindowsUiFrontend.WinUiFluent)]
    [InlineData("winforms", WindowsUiFrontend.WinForms)]
    [InlineData("classic", WindowsUiFrontend.WinForms)]
    [InlineData("unknown", null)]
    public void WindowsUiSelector_ParsesOverrides(string raw, WindowsUiFrontend? expected)
    {
        Assert.Equal(expected, WindowsUiSelector.ParseOverride(raw));
    }

    [Theory]
    [InlineData(10, 22631, WindowsUiFrontend.WinUiFluent)]
    [InlineData(10, 19045, WindowsUiFrontend.WinUiFluent)]
    [InlineData(10, 17763, WindowsUiFrontend.WinUiFluent)]
    [InlineData(10, 15063, WindowsUiFrontend.WinForms)]
    [InlineData(6, 9600, WindowsUiFrontend.WinForms)]
    public void WindowsUiSelector_SelectsForOsVersion(int major, int build, WindowsUiFrontend expected)
    {
        Assert.Equal(expected, WindowsUiSelector.SelectForWindowsVersion(major, build));
    }
}

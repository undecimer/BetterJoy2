using BetterJoy.App;
using Xunit;

namespace BetterJoy.Tests;

public sealed class UiFrontendSelectorTests
{
    [Theory]
    [InlineData("adwaita", UiFrontend.Adwaita)]
    [InlineData("gtk", UiFrontend.Adwaita)]
    [InlineData("GTK4", UiFrontend.Adwaita)]
    [InlineData("libadwaita", UiFrontend.Adwaita)]
    [InlineData("gnome", UiFrontend.Adwaita)]
    [InlineData("avalonia", UiFrontend.Avalonia)]
    [InlineData("fallback", UiFrontend.Avalonia)]
    [InlineData("fluent", UiFrontend.Avalonia)]
    [InlineData("unknown", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseFrontendOverride_ParsesExpectedValues(string? raw, UiFrontend? expected)
    {
        Assert.Equal(expected, UiFrontendSelector.ParseFrontendOverride(raw));
    }

    [Theory]
    [InlineData("GNOME", null, true)]
    [InlineData("ubuntu:GNOME", "ubuntu", true)]
    [InlineData("GNOME-Classic:GNOME", null, true)]
    [InlineData("pop:GNOME", null, true)]
    [InlineData(null, "gnome-wayland", true)]
    [InlineData("KDE", "plasma", false)]
    [InlineData("Hyprland", "hyprland", false)]
    [InlineData("XFCE", "xfce", false)]
    [InlineData("sway", "sway", false)]
    [InlineData("X-Cinnamon", "cinnamon", false)]
    [InlineData(null, null, false)]
    public void IsGnomeDesktop_DetectsGnomeAccurately(string? xdgCurrentDesktop, string? desktopSession, bool expected)
    {
        Assert.Equal(expected, UiFrontendSelector.IsGnomeDesktop(xdgCurrentDesktop, desktopSession));
    }

    [Fact]
    public void Select_HonorsEqualsUiOverrideAndStripsArg()
    {
        var result = UiFrontendSelector.Select(["--foo", "--ui=avalonia", "--bar"], out var remaining);
        Assert.Equal(UiFrontend.Avalonia, result);
        Assert.Equal(["--foo", "--bar"], remaining);
    }

    [Fact]
    public void Select_HonorsSpaceSeparatedUiOverrideAndStripsArgs()
    {
        var result = UiFrontendSelector.Select(["--ui", "adwaita", "--baz"], out var remaining);
        Assert.Equal(UiFrontend.Adwaita, result);
        Assert.Equal(["--baz"], remaining);
    }
}

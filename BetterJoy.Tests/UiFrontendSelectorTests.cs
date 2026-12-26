using System;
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
    [InlineData("kde", UiFrontend.KdeBreeze)]
    [InlineData("plasma", UiFrontend.KdeBreeze)]
    [InlineData("breeze", UiFrontend.KdeBreeze)]
    [InlineData("kirigami", UiFrontend.KdeBreeze)]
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

    [Theory]
    [InlineData("KDE", "plasma", true)]
    [InlineData("KDE", null, true)]
    [InlineData(null, "plasmawayland", true)]
    [InlineData(null, "plasmax11", true)]
    [InlineData("GNOME", "gnome", false)]
    [InlineData("Hyprland", null, false)]
    [InlineData(null, null, false)]
    public void IsKdeDesktop_DetectsKdeAccurately(string? xdgCurrentDesktop, string? desktopSession, bool expected)
    {
        Assert.Equal(expected, UiFrontendSelector.IsKdeDesktop(xdgCurrentDesktop, desktopSession));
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
        var expected = OperatingSystem.IsLinux() ? UiFrontend.Adwaita : UiFrontend.Avalonia;
        Assert.Equal(expected, result);
        Assert.Equal(["--baz"], remaining);
    }

    [Fact]
    public void Select_HonorsKdeOverride()
    {
        var result = UiFrontendSelector.Select(["--ui=breeze"], out var remaining);
        var expected = OperatingSystem.IsLinux() ? UiFrontend.KdeBreeze : UiFrontend.Avalonia;
        Assert.Equal(expected, result);
        Assert.Empty(remaining);
    }
}

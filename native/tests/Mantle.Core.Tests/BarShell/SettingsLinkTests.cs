using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.BarShell;
using Xunit;

namespace Mantle.Core.Tests.BarShell;

public class SettingsLinkTests
{
    readonly List<string> _asked = new();

    Task<SettingsLink.Said> Open(string target, string? mantleNo = null, string? windowsNo = null) => SettingsLink.OpenAsync(target,
        a => { _asked.Add("mantle " + $"{a["section"]}/{a["page"]}/{a["row"]}"); return Task.FromResult(mantleNo == null ? CommandResult.Success() : CommandResult.Fail(mantleNo)); },
        t => { _asked.Add("windows " + t); return windowsNo; });

    [Theory]
    [InlineData("ms-settings:", "//")]
    [InlineData("ms-settings:network-wifi", "internet/wifi/network.wifi")]
    [InlineData("ms-settings:apps-volume", "system/sound/sound.mixer")]
    [InlineData("ms-settings:batterysaver", "system/power/power.saver")]
    [InlineData("ms-settings:taskbar", "personalization/taskbar/personalization.taskbar.mantle")]
    public async Task BAR_571_629_a_settings_link_opens_mantle_settings_at_its_page_and_never_windows(string target, string page)
    {
        var said = await Open(target);
        Assert.True(said.Ok);
        Assert.Null(said.FellBack);
        Assert.Equal(new[] { "mantle " + page }, _asked);
    }

    /// Every address the quick settings panel links to has a page in Mantle: none of them may go to Windows.
    [Theory]
    [InlineData("ms-settings:bluetooth")]
    [InlineData("ms-settings:network-airplanemode")]
    [InlineData("ms-settings:privacy-radios")]
    [InlineData("ms-settings:network")]
    [InlineData("ms-settings:sound")]
    public void Every_settings_page_the_panel_links_to_is_mantles_own(string target)
    {
        var a = SettingsLink.ArgsFor(target);
        Assert.False(string.IsNullOrEmpty((string?)a?["section"]));
        Assert.False(string.IsNullOrEmpty((string?)a?["page"]));
    }

    [Theory]
    [InlineData("ms-availablenetworks:")]
    [InlineData("ms-actioncenter:controlcenter/&showFooter=true")]
    [InlineData("ms-settings:no-such-page")]
    public async Task What_mantle_has_no_page_for_is_windows_own_and_nothing_fell_back(string target)
    {
        Assert.Equal(new SettingsLink.Said(), await Open(target));
        Assert.Equal(new[] { "windows " + target }, _asked);
    }

    [Fact]
    public async Task BAR_624_a_wifi_list_windows_will_not_open_leads_to_the_wifi_settings()
    {
        var said = await Open("ms-availablenetworks:", windowsNo: "no app opens it");
        Assert.Equal(new SettingsLink.Said(), said);
        Assert.Equal(new[] { "windows ms-availablenetworks:", "mantle internet/wifi/network.wifi" }, _asked);

        _asked.Clear();
        said = await Open("ms-availablenetworks:", mantleNo: "it is starting", windowsNo: "no app opens it");
        Assert.Equal("no app opens it; then it is starting; then no app opens it", said.Failed);
        Assert.Equal(3, _asked.Count);   // and it ends there
    }

    [Fact]
    public async Task When_mantle_settings_does_not_open_windows_does_and_says_why()
    {
        var said = await Open("ms-settings:sound", mantleNo: "it is starting");
        Assert.True(said.Ok);
        Assert.Equal("it is starting", said.FellBack);
        Assert.Equal(2, _asked.Count);
        Assert.Equal("windows ms-settings:sound", _asked[1]);
    }

    [Fact]
    public async Task When_neither_opens_both_reasons_are_said_and_a_throw_is_a_reason()
    {
        var said = await Open("ms-settings:sound", mantleNo: "it is starting", windowsNo: "Windows refused");
        Assert.False(said.Ok);
        Assert.Equal("it is starting; then Windows refused", said.Failed);
        var threw = await SettingsLink.OpenAsync("ms-settings:sound", _ => throw new InvalidOperationException("x"), _ => throw new InvalidOperationException("y"));
        Assert.False(threw.Ok);
        Assert.Contains("; then ", threw.Failed);
    }
}

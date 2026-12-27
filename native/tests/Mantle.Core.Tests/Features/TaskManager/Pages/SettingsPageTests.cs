using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

public class SettingsPageTests
{
    static void T(Func<ShellRig, SettingsPage, Task> body, Action<ShellRig>? first = null, params string[] pages) => HostLoop.Run(async (_, time) =>
    {
        var r = new ShellRig(time);
        first?.Invoke(r);
        var made = new[] { ("processes", (Func<TaskPage>)(() => new ListPage("Processes", 10))) }
            .Concat(pages.Select((p, i) => (p, (Func<TaskPage>)(() => new ListPage("Page " + p, 20 + i)))))
            .Append(("settings", () => new SettingsPage())).ToArray();
        r.Start(pages: made);
        r.Shell.View(true, true, false);
        r.Shell.Open("settings");
        await r.Settle();
        await body(r, (SettingsPage)r.Shell.Page!);
        r.Shell.Close();
    });

    static SettingRow Row(SettingsPage p, string key) => p.Cards.SelectMany(c => c.Rows).Single(r => r.Key == key);

    [Fact]
    public void It_is_the_last_line_of_the_rail_reads_nothing_and_has_no_search() => T((r, p) =>
    {
        Assert.Equal(PagePlace.Foot, r.Shell.Rail[^1].Place);
        Assert.Equal("Settings", r.Shell.Title);
        Assert.False(r.Shell.CanSearch);
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
        return Task.CompletedTask;
    });

    [Fact]
    public void Only_settings_of_pages_that_are_there_show()
    {
        T((r, p) =>
        {
            Assert.Equal(new[] { "startPage", "updateSpeed", "alwaysOnTop", "minimizeOnUse", "hideWhenMinimized", "askBeforeEfficiency" }, p.Cards.SelectMany(c => c.Rows).Select(x => x.Key));
            Assert.Equal(new[] { "processes" }, Row(p, "startPage").Choices.Select(c => c.Id));
            return Task.CompletedTask;
        });
        T((r, p) =>
        {
            Assert.Equal(new[] { "", "Window management", "Other options", "Efficiency mode" }, p.Cards.Select(c => c.Title));
            Assert.Equal(new[] { "fullAccountName", "historyAllProcesses" }, p.Cards[2].Rows.Select(x => x.Key));
            Assert.Equal(new[] { "processes", "details", "apphistory" }, Row(p, "startPage").Choices.Select(c => c.Id));
            return Task.CompletedTask;
        }, null, "details", "apphistory");
    }

    [Fact]
    public void A_choice_is_picked_from_its_menu_saved_and_shown() => T(async (r, p) =>
    {
        var row = Row(p, "updateSpeed");
        Assert.Equal("Normal", row.Words);
        r.Shell.ShowMenu(SettingsPage.MenuOf("updateSpeed"), SettingsPage.Menu(row));
        Assert.Equal("Normal", r.Shell.Menu!.Model.Items.Single(i => i.Checked == true).Label);
        r.Shell.Menu.Model.Down(); r.Shell.Menu.Model.Down();   // it starts on its first line, High
        await r.Shell.PressMenuAsync();
        Assert.Null(r.Shell.Menu);
        Assert.Equal("Low", Row(p, "updateSpeed").Words);
        Assert.Equal("low", (string?)r.Saved["tm"]["updateSpeed"]);
        Assert.Equal(4000, r.Shell.TickMs);
    });

    [Fact]
    public void A_switch_is_saved_and_the_start_page_is_where_the_next_window_opens() => T(async (r, p) =>
    {
        await r.Shell.PickAsync(SettingsPage.Set("alwaysOnTop", "true"));
        Assert.True(Row(p, "alwaysOnTop").On);
        Assert.True(r.Shell.Settings.AlwaysOnTop);
        await r.Shell.PickAsync(SettingsPage.Set("startPage", "details"));
        Assert.Equal("Page details", Row(p, "startPage").Words);
        r.Shell.Open();
        Assert.Equal("details", r.Shell.PageId);
    }, null, "details");

    [Fact]
    public void A_change_that_was_not_saved_goes_back_and_its_own_row_says_why() => T(async (r, p) =>
    {
        await r.Shell.PickAsync(SettingsPage.Set("minimizeOnUse", "true"));
        Assert.False(Row(p, "minimizeOnUse").On);
        Assert.Contains("the disk is full", Row(p, "minimizeOnUse").Note);
        Assert.Null(Row(p, "alwaysOnTop").Note);
        r.SaveWhy = null;
        await r.Shell.PickAsync(SettingsPage.Set("minimizeOnUse", "true"));
        Assert.True(Row(p, "minimizeOnUse").On);
        Assert.Null(Row(p, "minimizeOnUse").Note);
    }, r => r.SaveWhy = "the disk is full");

    [Fact]
    public void A_saved_start_page_this_Mantle_has_not_got_reads_as_Processes() => T((r, p) =>
    {
        Assert.Equal("Processes", Row(p, "startPage").Words);
        return Task.CompletedTask;
    }, r => r.Saved["tm"] = new JsonObject { ["startPage"] = "services" });
}

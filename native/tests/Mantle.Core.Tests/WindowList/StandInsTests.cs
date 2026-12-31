using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features.Pinned;
using Mantle.Core.Features.WindowList;
using Mantle.Core.Platform;
using Mantle.Core.State;
using Xunit;

namespace Mantle.Core.Tests.WindowList;

// lib/mantle-apps.test.js and lib/open-route.test.js for the app windows the native build has (BAR-196, BAR-203, BAR-291..294, BAR-305)
public class StandInsTests
{
    const string Png = "data:image/png;base64,AA";
    const string WinSettings = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";

    static WinEntry W(string hwnd, string? exe, string title, string? aumid = null) => new(hwnd, title, exe, 7, aumid, null, false, false, Png, "exe", false);
    static Pin P(string id, string? exe = null, string? aumid = null, string? target = null) => new() { Id = id, Name = id, Exe = exe?.ToLowerInvariant(), Aumid = aumid, Target = target, LnkPath = @"C:\p\" + id, Order = 0, IconPng = Png };
    static FeaturePiece F(bool on = true, bool ok = true, string reason = "", bool stopped = false, bool resting = false) => new("x", on, ok, reason, true, "", null, stopped, resting);
    static ValueTask<TaskList> Strip(WinEntry[] running, Pin[] pins, IReadOnlyDictionary<string, FeaturePiece>? features = null)
        => TaskStripBuilder.BuildAsync(new TaskStripBuilder.Input { Running = running, Pins = new PinnedResult(true, null, pins), Features = features });
    const string MediaPlayer = "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic";
    static ValueTask<TaskList> MediaPin(bool window, IReadOnlyDictionary<string, FeaturePiece>? features = null) => TaskStripBuilder.BuildAsync(new TaskStripBuilder.Input {
        Running = Array.Empty<WinEntry>(), Pins = new PinnedResult(true, null, new[] { P("media.lnk", aumid: MediaPlayer) }), Features = features, PlayerHasWindow = window });

    [Fact]
    public async Task A_pin_of_windows_media_player_stays_its_own_until_mantle_player_has_a_window()
    {
        Assert.Null(StandIns.StandInFor(P("a", aumid: MediaPlayer)));
        Assert.Same(StandIns.Player, StandIns.StandInFor(P("a", aumid: MediaPlayer), player: true));
        Assert.Null(StandIns.StandInFor(P("a", aumid: "SomeOne.Player_x!App"), player: true));
        var it = Assert.Single((await MediaPin(false)).Items);
        Assert.Equal(("media.lnk", null, null, Png), (it.Name, it.Mantle, it.StandInReason, it.Icon));
        var a = new Acts(); await TaskOpen.OpenAsync(await MediaPin(false), "media.lnk", false, a);
        Assert.Equal(new[] { "launch media.lnk" }, a.Did);
    }

    [Fact]
    public async Task With_a_window_the_media_player_pin_opens_mantle_player_and_when_it_cannot_windows_own_with_the_reason()
    {
        var it = Assert.Single((await MediaPin(true)).Items);
        Assert.Equal("Mantle Player", it.Name); Assert.Same(StandIns.Player, it.Mantle); Assert.Null(it.StandInReason);
        var a = new Acts(); await TaskOpen.OpenAsync(await MediaPin(true), "media.lnk", false, a);
        Assert.Equal(new[] { "player.open (the pinned icon)" }, a.Did);
        var off = new Dictionary<string, FeaturePiece> { ["player"] = F(on: false) };
        Assert.Equal("Mantle Player is switched off in the tray, so this opens Media Player", (await MediaPin(true, off)).Items[0].StandInReason);
        a = new Acts(); var r = await TaskOpen.OpenAsync(await MediaPin(true, off), "media.lnk", false, a, features: off);
        Assert.Equal("Mantle Player is switched off in the tray", r.FellBack); Assert.Equal(new[] { @"windows C:\p\media.lnk" }, a.Did);
    }

    [Fact]
    public void A_window_is_mantles_app_by_its_id_or_by_mantles_exe_and_the_exact_title()
    {
        Assert.Same(StandIns.Settings, StandIns.ForWindow("mantle.settings", @"C:\x\any.exe", "x"));
        Assert.Same(StandIns.TaskManager, StandIns.ForWindow(null, @"C:\x\MantleNative.exe", "Mantle Task Manager"));
        Assert.Same(StandIns.Settings, StandIns.ForWindow(null, null, "Mantle Settings"));
        Assert.Null(StandIns.ForWindow(null, @"C:\x\notepad.exe", "Mantle Settings"));
        Assert.Null(StandIns.ForWindow(null, @"C:\x\MantleNative.exe", "Mantle Settings - notes"));
    }

    /// BAR-291, BAR-292: Files, with a folder of its own the pin stays File Explorer's
    [Fact]
    public async Task A_pin_of_file_explorer_opens_mantle_files_unless_it_has_a_folder_or_files_is_off()
    {
        Assert.Same(StandIns.Files, StandIns.ForWindow("mantle.files", null, "x"));
        Assert.Same(StandIns.Files, StandIns.ForWindow(null, @"C:\x\MantleNative.exe", "Mantle Files"));
        Assert.Null(StandIns.ForWindow(null, @"C:\x\MantleNative.exe", "Mantle Files - notes"));
        Assert.Same(StandIns.Files, StandIns.StandInFor(P("a", aumid: "Microsoft.Windows.Explorer")));
        Assert.Same(StandIns.Files, StandIns.StandInFor(P("a", target: @"C:\Windows\explorer.exe")));
        var folder = P("a", target: @"C:\Windows\explorer.exe"); folder.Args = @"C:\Made up";
        Assert.Null(StandIns.StandInFor(folder));
        Assert.Null(StandIns.StandInFor(P("a", target: @"C:\Made up\myexplorer.exe")));

        var pins = new[] { P("explorer.lnk", aumid: "Microsoft.Windows.Explorer") };
        var it = Assert.Single((await Strip(Array.Empty<WinEntry>(), pins)).Items);
        Assert.Equal("Mantle Files", it.Name); Assert.Same(StandIns.Files, it.Mantle);
        var a = new Acts(); await TaskOpen.OpenAsync(await Strip(Array.Empty<WinEntry>(), pins), "explorer.lnk", false, a);
        Assert.Equal(new[] { "files.open (the pinned icon)" }, a.Did);

        // a running Mantle Files is that same icon, not a second one
        it = Assert.Single((await Strip(new[] { W("5", @"C:\x\MantleNative.exe", "Mantle Files") }, pins)).Items);
        Assert.Equal(new[] { "5" }, it.Windows.Select(w => w.Hwnd));
        // its right-click menu is File Explorer's (BAR-330), from the pin and from a window without one
        Assert.True(Mantle.Core.Features.JumpList.JumpRules.IsFiles(Mantle.Core.Features.JumpList.JumpApp.Of(it)));
        it = Assert.Single((await Strip(new[] { W("5", @"C:\x\MantleNative.exe", "Mantle Files") }, Array.Empty<Pin>())).Items);
        Assert.True(Mantle.Core.Features.JumpList.JumpRules.IsFiles(Mantle.Core.Features.JumpList.JumpApp.Of(it)));

        var off = new Dictionary<string, FeaturePiece> { ["files"] = F(on: false) };
        Assert.Equal("Mantle Files is switched off in the tray, so this opens File Explorer", (await Strip(Array.Empty<WinEntry>(), pins, off)).Items[0].StandInReason);
    }

    [Fact]
    public void A_pin_of_windows_settings_or_task_manager_is_stood_in_for_and_mantles_own_pin_is_known_by_id_alone()
    {
        Assert.Same(StandIns.Settings, StandIns.StandInFor(P("a", aumid: WinSettings)));
        Assert.Same(StandIns.Settings, StandIns.StandInFor(P("a", exe: @"C:\Windows\ImmersiveControlPanel\SystemSettings.exe")));
        Assert.Same(StandIns.Settings, StandIns.StandInFor(P("a", target: "ms-settings:display")));
        Assert.Same(StandIns.TaskManager, StandIns.StandInFor(P("a", target: @"C:\Windows\System32\Taskmgr.exe")));
        Assert.Null(StandIns.StandInFor(P("a", exe: @"C:\x\electron.exe")));
        Assert.Same(StandIns.TaskManager, StandIns.ForPin(P("a", exe: @"C:\x\electron.exe", aumid: "Mantle.TaskManager")));
        Assert.Null(StandIns.ForPin(P("a", exe: @"C:\x\electron.exe")));
    }

    [Fact]
    public void Why_mantles_cannot_open_is_said_in_words()
    {
        static IReadOnlyDictionary<string, FeaturePiece> D(FeaturePiece f) => new Dictionary<string, FeaturePiece> { ["settings"] = f };
        Assert.Null(StandIns.Unavailable(StandIns.Settings, null));
        Assert.Null(StandIns.Unavailable(StandIns.Settings, ImmutableSortedDictionary<string, FeaturePiece>.Empty));   // not read yet
        Assert.Null(StandIns.Unavailable(StandIns.Settings, D(F())));
        Assert.Equal("Mantle Task Manager is not loaded", StandIns.Unavailable(StandIns.TaskManager, D(F())));
        Assert.Equal("Mantle Settings is switched off in the tray", StandIns.Unavailable(StandIns.Settings, D(F(on: false))));
        Assert.Null(StandIns.Unavailable(StandIns.Settings, D(F(resting: true, stopped: true))));   // a press on the bar opens it during a game too
        Assert.Equal("Mantle Settings was stopped when Mantle put Windows back", StandIns.Unavailable(StandIns.Settings, D(F(stopped: true))));
        Assert.Equal("Mantle Settings is down: its window broke", StandIns.Unavailable(StandIns.Settings, D(F(ok: false, reason: "its window broke"))));
        Assert.Equal("Mantle Settings is down: it did not say why", StandIns.Unavailable(StandIns.Settings, D(F(ok: false))));
    }

    [Fact]
    public void The_icons_ship_with_the_build_and_a_missing_one_says_so()
    {
        foreach (var a in StandIns.All) {
            var (icon, why) = StandIns.IconOf(a);
            Assert.Null(why);
            Assert.StartsWith("data:image/png;base64,iVBOR", icon, StringComparison.Ordinal);
        }
        var gone = StandIns.IconOf(StandIns.Settings with { Icon = "nothing-64.png" });
        Assert.Null(gone.Icon);
        Assert.Equal("Mantle's Mantle Settings icon is missing (nothing-64.png: not in this build; run node tools/make-icons.js)", gone.Reason);
    }

    [Fact]
    public async Task Windows_pin_keeps_its_place_and_becomes_mantles_app_with_mantles_windows()
    {
        var l = await Strip(new[] { W("1", @"C:\m\MantleNative.exe", "Mantle Settings") }, new[] { P("set.lnk", aumid: WinSettings), P("notes.lnk", exe: @"C:\x\notes.exe") });
        Assert.Equal(new[] { "set.lnk", "notes.lnk" }, l.Items.Select(i => i.Id));
        var it = l.Items[0];
        Assert.Equal("Mantle Settings", it.Name);
        Assert.Same(StandIns.Settings, it.Mantle);
        Assert.False(it.SelfPin);
        Assert.Null(it.StandInReason);
        Assert.Equal(StandIns.IconOf(StandIns.Settings).Icon, it.Icon);
        Assert.Equal("1", Assert.Single(it.Windows).Hwnd);
    }

    [Fact]
    public async Task A_stand_in_that_cannot_open_says_so_on_the_icon()
    {
        var off = new Dictionary<string, FeaturePiece> { ["settings"] = F(on: false) };
        var l = await Strip(Array.Empty<WinEntry>(), new[] { P("set.lnk", aumid: WinSettings) }, off);
        Assert.Equal("Mantle Settings is switched off in the tray, so this opens Windows Settings", l.Items[0].StandInReason);
    }

    [Fact]
    public async Task Each_running_mantle_app_is_its_own_entry_and_no_pin_of_the_shared_exe_swallows_it()
    {
        const string exe = @"C:\m\electron.exe";
        var l = await Strip(new[] { W("1", exe, "Mantle Settings"), W("2", exe, "Mantle Task Manager"), W("3", exe, "Some page") }, new[] { P("dev.lnk", exe: exe), P("mine.lnk", exe: exe, aumid: "Mantle.TaskManager") });
        Assert.Equal(new[] { "dev.lnk", "mine.lnk", "running:mantle.settings" }, l.Items.Select(i => i.Id));
        Assert.Equal("3", Assert.Single(l.Items[0].Windows).Hwnd);
        Assert.True(l.Items[1].SelfPin);
        Assert.Equal("2", Assert.Single(l.Items[1].Windows).Hwnd);
        Assert.Equal("Mantle Settings", l.Items[2].Name);
        Assert.Equal("running", l.Items[2].Kind);
    }

    sealed class Acts : ITaskActions
    {
        public readonly List<string> Did = new();
        public bool Dry, Dialog;
        public string? MantleErr, WindowsErr;
        public bool DryRun => Dry;
        public bool WaitsForDialog(TaskWindow w) => Dialog;
        public ValueTask<string?> OpenMantleAsync(OwnApp app, string via) { Did.Add($"{app.Command} ({via})"); return ValueTask.FromResult(MantleErr); }
        public ValueTask<string?> OpenWindowsOwnAsync(string target) { Did.Add("windows " + target); return ValueTask.FromResult(WindowsErr); }
        public ValueTask<string?> FocusAsync(TaskWindow w) { Did.Add("focus " + w.Hwnd); return ValueTask.FromResult<string?>(null); }
        public ValueTask<string?> MinimizeAsync(TaskWindow w) { Did.Add("minimize " + w.Hwnd); return ValueTask.FromResult<string?>(null); }
        public ValueTask<string?> CloseAsync(TaskWindow w) { Did.Add("close " + w.Hwnd); return ValueTask.FromResult<string?>(null); }
        public ValueTask<TaskOpenResult> LaunchAsync(TaskItem item, bool fresh) { Did.Add("launch " + item.Id); return ValueTask.FromResult(new TaskOpenResult(true, null, "launched")); }
    }

    [Theory]
    [InlineData(true, false, "minimize 5")]   // the window you are in
    [InlineData(true, true, "focus 5")]       // the same, with its own Open box over it: the box comes forward, nothing goes under it
    [InlineData(false, false, "focus 5")]
    [InlineData(false, true, "focus 5")]
    public async Task A_click_never_minimises_a_window_whose_dialog_waits_for_an_answer(bool active, bool dialog, string want)
    {
        var one = new TaskItem("k", "Notes", "running", null, null, null, "none", new[] { new TaskWindow("5", 1, "page", active, false) });
        var list = new TaskList(true, null, new[] { one });
        var a = new Acts { Dialog = dialog };
        Assert.True((await TaskOpen.OpenAsync(list, "k", false, a)).Ok);
        Assert.True((await TaskOpen.WindowAsync(list, "5", "toggle", a)).Ok);   // the same click on its row or its card
        Assert.Equal(new[] { want, want }, a.Did);
    }

    static async Task<TaskList> Pinned() => await Strip(Array.Empty<WinEntry>(), new[] { P("set.lnk", aumid: WinSettings), P("notes.lnk", exe: @"C:\x\notes.exe") });

    [Fact]
    public async Task A_click_opens_mantles_and_when_it_cannot_windows_own_with_the_reason()
    {
        var list = await Pinned();
        var a = new Acts();
        var r = await TaskOpen.OpenAsync(list, "set.lnk", false, a);
        Assert.True(r.Ok);
        Assert.Null(r.FellBack);
        Assert.Equal(new[] { "settings.open (the pinned icon)" }, a.Did);

        // it did not come up: Windows' own, from the pin's own shortcut, and the bar gets the reason to show for a while
        a = new Acts { MantleErr = "its window broke" };
        r = await TaskOpen.OpenAsync(list, "set.lnk", false, a);
        Assert.True(r.Ok);
        Assert.Equal("its window broke", r.FellBack);
        Assert.Equal("opened Windows Settings: its window broke", r.Reason);
        Assert.Equal(new[] { "settings.open (the pinned icon)", @"windows C:\p\set.lnk" }, a.Did);

        // known to be off: Mantle's is not even asked
        a = new Acts();
        r = await TaskOpen.OpenAsync(list, "set.lnk", false, a, features: new Dictionary<string, FeaturePiece> { ["settings"] = F(on: false) });
        Assert.Equal("Mantle Settings is switched off in the tray", r.FellBack);
        Assert.Equal(new[] { @"windows C:\p\set.lnk" }, a.Did);

        // resting for a game: Mantle's is asked, and opens
        a = new Acts();
        r = await TaskOpen.OpenAsync(list, "set.lnk", false, a, features: new Dictionary<string, FeaturePiece> { ["settings"] = F(resting: true, stopped: true) });
        Assert.Null(r.FellBack);
        Assert.Equal(new[] { "settings.open (the pinned icon)" }, a.Did);

        // neither opened: a failure with both reasons
        a = new Acts { MantleErr = "its window broke", WindowsErr = "access is denied" };
        r = await TaskOpen.OpenAsync(list, "set.lnk", false, a);
        Assert.False(r.Ok);
        Assert.Equal(@"its window broke, and Windows Settings did not open either: Windows would not open C:\p\set.lnk: access is denied", r.Reason);
    }

    [Fact]
    public async Task A_test_run_opens_nothing_and_says_what_it_would_open()
    {
        var a = new Acts { Dry = true };
        var log = new List<string>();
        var r = await TaskOpen.OpenAsync(await Pinned(), "set.lnk", false, a, log.Add);
        Assert.True(r.DryRun);
        Assert.Equal("dry run: would open Mantle Settings", r.Reason);
        Assert.Empty(a.Did);
        Assert.Equal("mantle: launch dry run (--test): dry run: would open Mantle Settings", log[^1]);
        Assert.Equal(2, log.Count);   // the click's own line, then this one
    }

    [Fact]
    public async Task Windows_own_version_can_be_asked_for_and_only_of_a_mantle_app()
    {
        var list = await Pinned();
        var a = new Acts();
        Assert.True((await TaskOpen.OpenAsync(list, "set.lnk", false, a, windows: true)).Ok);
        Assert.Equal(new[] { @"windows C:\p\set.lnk" }, a.Did);
        var no = await TaskOpen.OpenAsync(list, "notes.lnk", false, a, windows: true);
        Assert.False(no.Ok);
        Assert.Equal("notes.lnk is not one of Mantle's apps, so it has no Windows version to open", no.Reason);
        Assert.Single(a.Did);
    }
}

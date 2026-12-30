using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Features.Icons;
using Mantle.Core.Features.Pinned;
using Mantle.Core.Features.WindowList;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Pinned;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.WindowList;

// The strip's pins beside the clicks: the folder watch, the cache, whose picture a pin wears, and what the log keeps
// (BAR-197, BAR-205, BAR-273, BAR-277..279, BAR-283, BAR-302, BAR-304).
public sealed class PinsServiceTests : IDisposable
{
    const string Png = "data:image/png;base64,AAAA";
    const string NotWatched = "the pinned shortcuts are not being watched, so a new pin only appears when the window list changes (the pins folder is missing)";

    readonly ManualScheduler _host = new();
    readonly FakePlatform _p = new();
    readonly TestDir _d = new("pinsvc");
    readonly List<TaskList> _got = new();
    readonly List<string> _log = new();

    public void Dispose() => _d.Dispose();

    static JsonElement J(string s) { using var doc = JsonDocument.Parse(s); return doc.RootElement.Clone(); }
    static string Q(string s) => JsonSerializer.Serialize(s);
    int Asked(string verb) => _p.Calls.Count(c => c.Verb == verb);

    TaskStripService Service(bool watch, ITaskActions? acts = null)
    {
        _p.SetStatus(PlatformState.Ok, "sidecar running", new PlatformInfo(9, true, "0"));
        _p.Answer("windows", "[]").Answer("icon", "{\"icon\":\"" + Png + "\"}");
        _p.Answer("pins", "{\"ok\":true,\"items\":[{\"index\":0,\"kind\":\"lnk\",\"name\":\"A\",\"lnk\":\"A.lnk\"}]}");
        _p.Handle("lnk", a => PlatformReply.Success(J("{\"items\":[" + string.Join(",", a.GetProperty("paths").EnumerateArray()
            .Select(x => "{\"path\":" + Q(x.GetString()!) + ",\"ok\":true,\"target\":" + Q(_d.File("apps/a.exe")) + "}")) + "]}")));
        return new TaskStripService(new TaskStripOptions {
            Platform = _p, Host = _host, PinsDir = _d.File("TaskBar"), ReadFavorites = () => new byte[] { 1 }, UserData = _d.Path,
            Publish = _got.Add, WatchPins = watch, Actions = acts, Log = _log.Add,
        });
    }

    void PinA() { _d.Write("apps/a.exe", "x"); _d.Write("TaskBar/A.lnk", "x"); }

    [Fact]
    public void A_pins_folder_that_cannot_be_watched_says_so_and_is_tried_again_after_30_seconds()
    {
        using var svc = Service(watch: true);
        svc.Start();
        _host.Advance(0);
        Assert.False(_got.Last().Ok);                          // no folder at all
        Assert.Contains("Windows' pinned-apps folder is missing", _got.Last().Reason);

        PinA();                                                // the folder is there now, the watch is not
        svc.Refresh("a test asked");
        _host.Advance(1000);
        Assert.Equal("A", Assert.Single(_got.Last().Items).Name);
        Assert.Contains(NotWatched, _got.Last().Reason);

        int before = _got.Count;
        _host.Advance(28_900);                                 // 29.9 s: not yet
        Assert.Equal(before, _got.Count);
        _host.Advance(100);                                    // the retry took: it counts as one change, still debounced
        Assert.Equal(before, _got.Count);
        _host.Advance(499);
        Assert.Equal(before, _got.Count);
        _host.Advance(1);
        Assert.Equal(before + 1, _got.Count);
        Assert.True(_got.Last().Ok);
        Assert.DoesNotContain("not being watched", _got.Last().Reason ?? "");
    }

    [Fact]
    public void The_pins_are_read_again_only_after_five_minutes_or_when_a_store_app_changed()
    {
        PinA();
        using var svc = Service(watch: false);
        svc.Start();
        _host.Advance(0);
        Assert.True(_got.Last().Ok, _got.Last().Reason);
        Assert.Equal((1, 1), (Asked("pins"), Asked("lnk")));

        _host.Advance(299_000);
        svc.Refresh("a test asked");
        _host.Advance(0);
        Assert.Equal(2, _got.Count);
        Assert.Equal((1, 1), (Asked("pins"), Asked("lnk")));   // 4 min 59 s: the read is kept
        _host.Advance(1000);
        svc.Refresh("a test asked");
        _host.Advance(0);
        Assert.Equal((2, 2), (Asked("pins"), Asked("lnk")));   // five minutes

        _host.Advance(2000);
        _p.Raise("appchanged");
        _host.Advance(0);
        Assert.Equal((3, 3), (Asked("pins"), Asked("lnk")));   // a Store app was installed, updated or removed
    }

    sealed class Launches : ITaskActions
    {
        public ValueTask<string?> FocusAsync(TaskWindow w) => ValueTask.FromResult<string?>(null);
        public ValueTask<string?> MinimizeAsync(TaskWindow w) => ValueTask.FromResult<string?>(null);
        public ValueTask<string?> CloseAsync(TaskWindow w) => ValueTask.FromResult<string?>(null);
        public ValueTask<TaskOpenResult> LaunchAsync(TaskItem item, bool fresh) => ValueTask.FromResult(TaskOpen.DryRun(item, fresh));
    }

    [Fact]
    public async Task A_click_logs_the_kind_and_the_window_count_and_never_the_apps_name()
    {
        var one = new TaskItem("k1", "Secret Diary", "pinned", null, null, null, "none", new[] { new TaskWindow("5", 1, "my page", true, false) });
        var none = new TaskItem("k2", "Secret Diary", "running", null, null, null, "none", Array.Empty<TaskWindow>());
        var list = new TaskList(true, null, new[] { one, none });
        await TaskOpen.OpenAsync(list, "k1", false, new Launches(), _log.Add);
        await TaskOpen.OpenAsync(list, "k2", true, new Launches(), _log.Add);
        Assert.Equal(new[] {
            "mantle: bar.open (pinned): 1 window(s), active=true, hwnd 5",
            "mantle: bar.open (running): 0 window(s), fresh",
        }, _log);
    }

    [Fact]
    public void A_failed_launch_is_logged_without_the_app_its_shortcut_or_its_id()
    {
        var it = new TaskItem("k", "Secret Diary", "pinned", null, "Diary.App", null, "none", Array.Empty<TaskWindow>()) { Pin = new Pin { Id = "k", LnkPath = @"C:\p\Secret Diary.lnk" } };
        Assert.Equal("Windows would not start the app from its shortcut: Access is denied", TaskOpen.ForLog(@"Windows would not start Secret Diary from C:\p\Secret Diary.lnk: Access is denied", it));
        Assert.Equal("Windows would not start the app (its app id): no answer", TaskOpen.ForLog("Windows would not start Secret Diary (Diary.App): no answer", it));
    }

    [Fact]
    public async Task A_launch_uses_the_shortcut_then_the_app_id_and_says_when_there_is_neither()
    {
        static TaskItem It(Pin? pin, string? aumid = null) => new("k", "App", "pinned", null, aumid, null, "none", Array.Empty<TaskWindow>()) { Pin = pin };
        async Task<TaskOpenResult> Open(TaskItem it) => await TaskOpen.OpenAsync(new TaskList(true, null, new[] { it }), "k", false, new Launches());
        Assert.Equal(@"dry run: would open C:\p\a.lnk", (await Open(It(new Pin { Id = "k", LnkPath = @"C:\p\a.lnk", Target = @"C:\a.exe", Aumid = "A.B" }))).Reason);
        Assert.Equal(@"dry run: would start shell:AppsFolder\A.B", (await Open(It(new Pin { Id = "k", Aumid = "A.B" }))).Reason);
        var no = await Open(It(null));
        Assert.False(no.Ok);
        Assert.Equal("App is not running and Mantle has nothing to start it from -- no shortcut and no app id (it is a running-apps entry, not a pin)", no.Reason);
        // a middle-click on an app that IS running: the reason never says it is not
        var up = It(null) with { Windows = new[] { new TaskWindow("0x1", 1, "Notes", true, false) } };
        var second = await TaskOpen.OpenAsync(new TaskList(true, null, new[] { up }), "k", true, new Launches());
        Assert.False(second.Ok);
        Assert.Equal("Mantle has nothing to start another copy of App from -- no shortcut and no app id (it is a running-apps entry, not a pin)", second.Reason);
    }

    [Fact]
    public async Task A_pin_wears_the_sidecars_picture_only_when_it_points_at_no_file()
    {
        PinA();
        _d.Write("TaskBar/Store.lnk", "x");
        SidecarCall call = (_, args, _) => ValueTask.FromResult(J("{\"items\":[" + string.Join(",", args["paths"]!.AsArray().Select(x => {
            string path = x!.GetValue<string>();
            string target = path.EndsWith("A.lnk", StringComparison.Ordinal) ? _d.File("apps/a.exe") : @"shell:AppsFolder\Contoso.App_8wekyb3d8bbwe!App";
            return "{\"path\":" + Q(path) + ",\"ok\":true,\"target\":" + Q(target) + ",\"iconPng\":\"" + Png + "\"}";
        })) + "]}"));
        var r = await PinnedReader.ListAsync(new PinnedOptions { PinsDir = _d.File("TaskBar"), Call = call });
        Assert.True(r.Ok, r.Reason);
        Assert.Null(r.Items.Single(x => x.Name == "A").IconPng);        // its own file's icon is asked for, sharp and fresh
        Assert.Equal(Png, r.Items.Single(x => x.Name == "Store").IconPng);
    }

    [Fact]
    public void A_store_app_pinned_from_the_menu_starts_from_its_app_id_not_from_its_exe()
    {
        var o = PinOverlay.Norm(J("{\"add\":[" +
            "{\"id\":\"s\",\"name\":\"Store app\",\"exe\":\"C:\\\\WindowsApps\\\\s.exe\",\"aumid\":\"Contoso.App_8wekyb3d8bbwe!App\"}," +
            "{\"id\":\"d\",\"name\":\"Desk app\",\"exe\":\"C:\\\\Apps\\\\d.exe\"}]}"));
        var pins = o.Apply(Array.Empty<Pin>());
        Assert.Equal(new[] { "s", "d" }, pins.Select(x => x.Id));
        Assert.Null(pins[0].LnkPath);
        Assert.Null(pins[0].Target);
        Assert.Null(pins[0].IconPath);
        Assert.Equal("Contoso.App_8wekyb3d8bbwe!App", pins[0].Aumid);
        Assert.Equal(@"C:\Apps\d.exe", pins[1].Target);
    }

    static TaskStripBuilder.Input In(SidecarCall call, params Pin[] pins) => new() {
        Icons = new IconResolver(call, () => 0, () => null), Pins = new PinnedResult(true, null, pins), Running = new List<WinEntry>(),
    };

    [Fact]
    public async Task A_picture_is_looked_for_in_the_icon_file_then_the_target_the_exe_and_the_app_id()
    {
        var asked = new List<string>();
        SidecarCall call = (verb, args, _) => {
            asked.Add(verb + " " + (args["path"] ?? args["aumid"])!.GetValue<string>());
            return ValueTask.FromResult(J(verb == "app" ? "{\"ok\":true,\"iconPng\":\"" + Png + "\"}" : "{\"icon\":null}"));
        };
        var pin = new Pin { Id = "a", Name = "A", IconPath = @"C:\i.dll", IconIndex = 0, Target = @"C:\t.lnk", Exe = @"c:\e.exe", Aumid = "Contoso.App_8wekyb3d8bbwe!App" };
        var list = await TaskStripBuilder.BuildAsync(In(call, pin));
        Assert.Equal(new[] { @"icon C:\i.dll", @"icon C:\t.lnk", @"icon c:\e.exe", "app Contoso.App_8wekyb3d8bbwe!App" }, asked);
        Assert.Equal(Png, list.Items.Single().Icon);
    }

    [Fact]
    public async Task What_is_wrong_with_a_pin_is_on_its_icon_or_in_the_lists_note_when_it_has_a_picture()
    {
        const string gone = "the app this pin points at is gone (it was uninstalled or moved)";
        SidecarCall call = (_, args, _) => ValueTask.FromResult(J(args["path"]!.GetValue<string>() == @"C:\with.exe" ? "{\"icon\":\"" + Png + "\"}" : "{\"icon\":null}"));
        var list = await TaskStripBuilder.BuildAsync(In(call,
            new Pin { Id = "1", Name = "With", Order = 0, IconPath = @"C:\with.exe", Reason = gone },
            new Pin { Id = "2", Name = "Without", Order = 1, IconPath = @"C:\without.exe", Reason = gone }));
        Assert.True(list.Ok);
        Assert.Equal("With: " + gone, list.Reason);
        Assert.Null(list.Items[0].IconReason);
        Assert.Equal(gone + " -- no icon (without.exe: Windows had no icon for it)", list.Items[1].IconReason);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features;
using Mantle.Core.Features.RamReclaim;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Mantle.Core.Tests.Features.Settings;
using Xunit;
using static Mantle.Core.Tests.Features.RamReclaim.RamBench;

namespace Mantle.Core.Tests.Features.RamReclaim;

/// <summary>[Feature("ramreclaim")] (lib/features/ramreclaim.test.js, part 2): the start, the two commands and every road out.
/// A --live rig here has a registry in memory in place of Windows'.</summary>
public class RamReclaimFeatureTests
{
    const string Snapshot = """
{"t":1,"cpus":8,"idle":0,"parentPid":1,"procs":[
 {"pid":10,"ppid":1,"created":"134000000000000100","file":"SearchHost.exe","session":1,"pws":25165824},
 {"pid":11,"ppid":10,"created":"134000000000000200","file":"msedgewebview2.exe","session":1,"pws":20971520},
 {"pid":20,"ppid":1,"created":"134000000000000100","file":"Widgets.exe","session":1,"pws":3145728}]}
""";

    static void T(Func<Rig, RamBench, Task> body, bool test = false) => HostLoop.Run(async (_, time) =>
    {
        using var b = new RamBench();
        var r = new Rig(time, test);
        r.Platform.Start();
        r.Platform.Answer("taskmgr.snapshot", Snapshot);
        await body(r, b);
    });

    static FeatureAttribute Attr => typeof(RamReclaimFeature).GetCustomAttribute<FeatureAttribute>()!;
    static async Task Up(Rig r, RamBench b, SafeFile? files = null)
    {
        r.Host.Load(new[] { FeatureDescriptor.Of(Attr, () => new RamReclaimFeature(new(b.Dir.Path, files ?? new SafeFile(WriteGate.Scratch(b.Dir.Path)), new HostClock(r.Time), b.Reg))) });
        await r.Host.Installed;
    }
    static async Task<JsonElement> Call(Rig r, string verb, JsonObject? a = null) { var c = await r.Bus.CallAsync("ramreclaim." + verb, a); Assert.True(c.Ok); return c.Result; }
    static Task<JsonElement> Put(Rig r, string id, bool on) => Call(r, "set", new() { ["id"] = id, ["on"] = on });
    static async Task<JsonElement> Piece(Rig r, string id) => (await Call(r, "list")).GetProperty("pieces").EnumerateArray().First(p => p.GetProperty("id").GetString() == id);
    static string? S_(JsonElement e, string k) => e.GetProperty(k).GetString();
    static bool B(JsonElement e, string k) => e.GetProperty(k).GetBoolean();
    static MemoryStore Store(Rig r) => r.Stores.Get(@"features\ramreclaim.json");

    [Fact]
    public void The_module_fields_are_Electrons()
    {
        Assert.Equal(("ramreclaim", "Turn off Windows pieces Mantle replaces (saves memory)", true, false), (Attr.Name, Attr.Label, Attr.DefaultOn, Attr.Rest));
        Assert.Empty(Attr.Chords);
    }

    [Fact]
    public void Only_a_live_run_that_is_no_test_gets_Windows_registry()
    {
        foreach (var (test, live) in new[] { (true, false), (true, true), (false, false) })
            Assert.False(((RamGuard)RamReclaimFeature.RegistryFor(new(test, live), () => null)).Real);
    }

    [Fact]
    public void The_start_applies_the_defaults_and_the_list_says_what_is_so() => T(async (r, b) =>
    {
        b.Reg[W] = 1; b.Reg[L] = 1;
        await Up(r, b);
        Assert.Equal((0u, 0u, 1u), (b.Reg[W], b.Reg[S], b.Reg[L]));
        Assert.True(System.IO.File.Exists(b.Dir.File(@"features\ramreclaim-journal.json")));
        Assert.True(r.Logged("start: 2 Windows piece(s) kept off"));
        var list = await Call(r, "list");
        Assert.True(B(list, "ok") && B(list, "on") && !B(list, "test"));
        Assert.Equal(JsonValueKind.Null, list.GetProperty("measureReason").ValueKind);
        Assert.Equal(RamPieces.All.Select(p => p.Id), list.GetProperty("pieces").EnumerateArray().Select(p => S_(p, "id")));
        static IEnumerable<string> Names(JsonElement e) => e.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal);
        Assert.Equal("journalError measureReason measuredAt ok on pieces test".Split(' '), Names(list));
        Assert.All(list.GetProperty("pieces").EnumerateArray(), p => Assert.Equal(
            "action admin breaks defaultOn effect help how id keptForSignOut kind label mantleChanged ram ramNote reason removal since state wanted why".Split(' '), Names(p)));
        var w = await Piece(r, W);
        Assert.Equal("applied", S_(w, "state"));
        Assert.True(B(w, "mantleChanged") && B(w, "wanted") && w.GetProperty("since").ValueKind == JsonValueKind.String);
        Assert.Equal("off", S_(await Piece(r, L), "state"));
        Assert.Equal(44, (await Piece(r, "search-window")).GetProperty("ram").GetProperty("mb").GetInt64());
        Assert.Equal(3, w.GetProperty("ram").GetProperty("mb").GetInt64());
        Assert.False(B((await Piece(r, L)).GetProperty("ram"), "running"));
        var listed = await Piece(r, "search-window");
        Assert.True(B(listed, "admin"));
        Assert.Contains("administrator", S_(listed, "why"));
        Assert.Equal("kept", S_(await Piece(r, "start-menu"), "state"));
    });

    [Fact]
    public void The_process_list_is_asked_for_at_most_every_15_s_and_once_at_a_time() => T(async (r, b) =>
    {
        int Asked() => r.Platform.Calls.Count(c => c.Verb == "taskmgr.snapshot");
        await Up(r, b);
        Assert.Equal(0, Asked());   // nobody looked yet
        var go = r.Platform.Hold("taskmgr.snapshot");
        var two = new[] { Call(r, "list"), Call(r, "list") };
        go();
        foreach (var t in two) Assert.Equal(JsonValueKind.Number, (await t).GetProperty("measuredAt").ValueKind);
        Assert.Equal(1, Asked());
        Assert.Equal(TimeSpan.FromSeconds(6), r.Platform.Calls.First(c => c.Verb == "taskmgr.snapshot").Timeout);
        r.Time.AdvanceMs(14000);
        await Call(r, "list");
        Assert.Equal(1, Asked());
        r.Time.AdvanceMs(1500);
        await Call(r, "list");
        Assert.Equal(2, Asked());
        r.Time.AdvanceMs(16000);
        r.Platform.Handle("taskmgr.snapshot", _ => Mantle.Core.Platform.PlatformReply.Success(FeatureOptions.Parse("{}")));
        var none = await Call(r, "list");
        Assert.Contains("memory is not shown right now", S_(none, "measureReason"));
        Assert.Equal(JsonValueKind.Null, none.GetProperty("measuredAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, none.GetProperty("pieces")[0].GetProperty("ram").ValueKind);
        Assert.True(r.Hub.Piece("ramreclaim").Ok);   // only the numbers are missing
    });

    [Fact]
    public void A_piece_is_switched_and_what_cannot_be_is_refused_in_words() => T(async (r, b) =>
    {
        b.Reg[L] = 1;
        await Up(r, b);
        var on = await Put(r, L, true);
        Assert.True(B(on, "ok") && B(on, "value"));
        Assert.False(on.TryGetProperty("dryRun", out _));
        Assert.Equal(0u, b.Reg[L]);
        Assert.True(B(await Put(r, L, false), "ok"));
        Assert.Equal(1u, b.Reg[L]);
        int n = b.Reg.Writes.Count;
        var no = await Put(r, "search-window", true);
        Assert.False(B(no, "ok"));
        Assert.Contains("administrator", S_(no, "reason"));
        Assert.Equal("Mantle does not know that piece", S_(await Put(r, "nope", true), "reason"));
        Assert.False(B(await Call(r, "set"), "ok"));
        Assert.Equal(n, b.Reg.Writes.Count);
    });

    [Fact]
    public void A_refused_change_springs_back_and_an_unsaved_choice_changes_nothing() => T(async (r, b) =>
    {
        b.Reg[L] = 1;
        await Up(r, b);
        b.Reg.WriteFails = "Windows refused the change (access is denied)";
        var no = await Put(r, L, true);
        Assert.False(B(no, "ok"));
        Assert.Contains("access is denied", S_(no, "reason"));
        Assert.True(Store(r).TryGet("pieces", out var saved));
        Assert.False(B(saved, L));
        Assert.False(B(await Piece(r, L), "wanted"));
        b.Reg.WriteFails = null;
        Store(r).FailWrites = "the disk is full";
        Assert.Equal("Mantle could not save the choice: the disk is full", S_(await Put(r, L, true), "reason"));
        Assert.Equal(1u, b.Reg[L]);
    });

    [Fact]
    public void The_feature_off_puts_everything_back_and_a_choice_waits_for_it() => T(async (r, b) =>
    {
        b.Reg[W] = 1; b.Reg[L] = 1;
        await Up(r, b);
        r.Host.SetEnabled("ramreclaim", false, "test");
        Assert.Equal(1u, b.Reg[W]);
        Assert.False(b.Reg.Has(S));
        Assert.Empty(b.Entries);
        Assert.False(B(await Call(r, "list"), "on"));
        Assert.Equal("paused", S_(await Piece(r, W), "state"));
        var later = await Put(r, L, true);
        Assert.Equal("Saved. It takes effect when this feature is switched on in Mantle\u2019s features", S_(later, "reason"));
        Assert.Equal(1u, b.Reg[L]);
        r.Host.SetEnabled("ramreclaim", true, "test");
        Assert.Equal((0u, 0u, 0u), (b.Reg[W], b.Reg[S], b.Reg[L]));
    });

    [Fact]
    public void Quitting_puts_back_and_the_end_of_the_session_keeps_off_until_the_next_quit() => T(async (r, b) =>
    {
        b.Reg[W] = 1;
        await Up(r, b);
        await r.Host.StopAllAsync("Windows is ending the session (sign-out)");
        Assert.Equal((0u, 0u), (b.Reg[W], b.Reg[S]));
        Assert.True(r.Logged("stop (Windows is ending the session: the sign-in pieces stay off): done"));
        int n = b.Reg.Writes.Count;
        var next = new Rig(r.Time, false);
        next.Platform.Start();
        await Up(next, b);
        Assert.Equal(n, b.Reg.Writes.Count);
        await next.Host.StopAllAsync("quit");
        Assert.Equal(1u, b.Reg[W]);
        Assert.False(b.Reg.Has(S));
        Assert.Empty(b.Entries);
        Assert.True(next.Logged("stop (put back): done"));
    });

    [Fact]
    public void A_piece_in_error_at_sign_in_is_tried_once_more_after_a_minute() => T(async (r, b) =>
    {
        b.Reg[W] = 1;
        b.Reg.WriteFails = "Windows refused the change (access is denied)";
        await Up(r, b);
        var h = r.Hub.Piece("ramreclaim");
        Assert.False(h.Ok);
        Assert.Contains("Widgets board, loaded at sign-in: Windows refused the change", h.Reason);
        b.Reg.WriteFails = null;
        r.Time.AdvanceMs(59000);
        Assert.Equal(1u, b.Reg[W]);
        r.Time.AdvanceMs(2000);
        Assert.Equal(0u, b.Reg[W]);
        Assert.True(r.Logged("start, second try"));
        Assert.True(r.Hub.Piece("ramreclaim").Ok);
    });

    [Fact]
    public void The_second_try_is_the_last_and_a_stop_cancels_it() => T(async (r, b) =>
    {
        b.Reg[W] = 1;
        b.Reg.WriteFails = "Windows refused the change (busy)";
        await Up(r, b);
        await r.Host.StopAllAsync("quit");
        b.Reg.WriteFails = null;
        r.Time.AdvanceMs(120000);
        Assert.Equal(1u, b.Reg[W]);
        Assert.Empty(b.Reg.Writes);
        Assert.False(r.Logged("second try"));
    });

    [Fact]
    public void A_test_run_reads_and_changes_nothing_of_Windows_and_says_so() => T(async (r, b) =>
    {
        b.Reg[W] = 1;
        await Up(r, b);
        Assert.True(B(await Call(r, "list"), "test"));
        Assert.Equal("applied", S_(await Piece(r, W), "state"));
        Assert.True(B(await Put(r, L, true), "dryRun"));
        await r.Host.StopAllAsync("quit");
        Assert.Equal(0, b.Reg.Reads);
        Assert.Empty(b.Reg.Writes);
        Assert.True(r.Logged("(test run: nothing was written)"));
    }, test: true);

    [Fact]
    public void A_test_run_that_may_not_write_its_folder_keeps_its_record_in_memory() => T(async (r, b) =>
    {
        await Up(r, b, new SafeFile(WriteGate.Never("not --live")));
        Assert.True(r.Hub.Piece("ramreclaim").Ok);
        Assert.Equal("applied", S_(await Piece(r, W), "state"));
        Assert.False(System.IO.File.Exists(b.Journal.Path));
    }, test: true);

    [Fact]
    public void A_live_run_beside_another_Mantle_changes_nothing_in_Windows_and_says_why() => T(async (r, b) =>
    {
        b.Dir.WriteLikeElectron(RamBench.File, Electron());
        b.Reg[W] = 1; b.Reg[S] = 0;   // the other Mantle has them; Windows put one back
        await Up(r, b, new SafeFile(WriteGate.Never("Electron Mantle is running")));
        Assert.Contains("another Mantle is running", r.Hub.Piece("ramreclaim").Reason);
        Assert.Contains("another Mantle is using it", S_(await Put(r, L, true), "reason"));
        await r.Host.StopAllAsync("quit");
        Assert.Empty(b.Reg.Writes);
        Assert.Equal(Electron(), System.IO.File.ReadAllText(b.Journal.Path));
    });

    [Fact]
    public void A_check_that_breaks_is_said_and_tried_again() => T(async (r, b) =>
    {
        b.Reg[W] = 1;
        b.Reg.OnWrite = () => throw new InvalidOperationException(@"C:\Made\Up");
        await Up(r, b);
        Assert.Equal((false, "could not check the Windows pieces: something went wrong in Mantle"), (r.Hub.Piece("ramreclaim").Ok, r.Hub.Piece("ramreclaim").Reason));
        Assert.False(r.Logged("Made"));
        b.Reg.OnWrite = null;
        r.Time.AdvanceMs(61000);
        Assert.True(r.Hub.Piece("ramreclaim").Ok);
        Assert.Equal(0u, b.Reg[W]);
        await r.Host.StopAllAsync("quit");
        Assert.Equal(1u, b.Reg[W]);   // the first try died after the record was made: the original is still known
    });

    [Fact]
    public void The_Settings_page_draws_what_the_feature_really_answers()
    {
        string live = "", off = "", test = "";
        T(async (r, b) =>
        {
            b.Reg[W] = 1; b.Reg[S] = 0; b.Reg[L] = 1;
            await Up(r, b);
            live = (await Call(r, "list")).GetRawText();
            r.Host.SetEnabled("ramreclaim", false, "test");
            off = (await Call(r, "list")).GetRawText();
        });
        T(async (r, b) => { await Up(r, b); test = (await Call(r, "list")).GetRawText(); }, test: true);

        Assert.Equal((SectionGroup.Mantle, 1006), (WindowsPiecesSection.Section.Group, WindowsPiecesSection.Section.Order));
        using (var t = Page(live))
        {
            Assert.Equal(("1 piece", "Still loaded from before: 3 MB. It goes at your next sign-in."), (t["ramreclaim.status"].Value.ToString(), t["ramreclaim.status"].Info));
            Assert.Equal((true, true, false), (t["ramreclaim." + W].Value.On, t["ramreclaim." + S].Value.On, t["ramreclaim." + L].Value.On));
            Assert.Contains("Saves memory from your next sign-in", t["ramreclaim." + W].Info);
            Assert.Contains("Windows already has this off", t["ramreclaim." + S].Info);
            Assert.Contains("Windows runs it", t["ramreclaim." + L].Info);
            foreach (var id in new[] { "search-window", "widgets-all", "widgets-package" })
            {
                Assert.Equal((false, true), (t["ramreclaim." + id].Value.On, t["ramreclaim." + id].Disabled));
                Assert.Contains($"Off and locked: {RamPieces.ById(id)!.Why} How: {RamPieces.ById(id)!.How}", t["ramreclaim." + id].Info);
            }
            Assert.Equal("Not running now", t["ramreclaim.start-menu"].Value.ToString());
            foreach (var note in new[] { "missing", "note.test", "note.off", "note.journal", "note.measure" }) Assert.False(t.Has("ramreclaim." + note), note);
        }
        using (var t = Page(off))
        {
            Assert.True(t.Has("ramreclaim.note.off"));
            Assert.Contains("Saved as on", t["ramreclaim." + W].Info);
        }
        using (var t = Page(test)) Assert.True(t.Has("ramreclaim.note.test"));
    }

    static PageTest Page(string list) => PageTest.Open("ramreclaim", WindowsPiecesPage.Page, new FakeRoad().Answer("ramreclaim.list", list));

    [Fact]
    public void The_log_names_no_key_path_or_app() => T(async (r, b) =>
    {
        b.Reg[W] = 1;
        await Up(r, b);
        await Put(r, L, true);
        await Call(r, "list");
        await r.Host.StopAllAsync("quit");
        foreach (var word in new[] { "Software\\", ".exe", b.Dir.Path, "HKCU" }) Assert.False(r.Logged(word), word);
    });
}

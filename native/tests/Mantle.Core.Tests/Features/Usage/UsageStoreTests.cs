using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Data;
using Mantle.Core.Features.Usage;
using Xunit;

namespace Mantle.Core.Tests.Features.Usage;

// The files on disk, with the store's checks of lib/features/usage.test.js, and one test per privacy rule of usage.js' header,
// named for the rule. Scratch folders and made-up apps only. A file held open stands for a delete or a rewrite that fails.
public sealed class UsageStoreTests : IDisposable
{
    static readonly UsageDays Days = UsageDaysTests.East;
    static long T(int d, int h, int m = 0) => Days.Ms(new DateTime(2026, 11, d, h, m, 0));
    static readonly long Now = T(18, 12);
    const string Today = "power-2026-11-18.jsonl", Yesterday = "power-2026-11-17.jsonl", First = "power-2026-11-16.jsonl";
    const string Title = "Letter to Sample Person", Person = "Sample Person";
    static readonly Regex Exe = new(@"\.exe|Example App|Alpha", RegexOptions.IgnoreCase);

    readonly TestDir _d = new("usage");
    readonly List<string> _log = [];
    readonly UsageStore _s;
    public UsageStoreTests() => _s = Make();
    public void Dispose()
    {
        // every test: what was logged names no app, no title and no folder
        try { Assert.DoesNotContain(_log, l => Exe.IsMatch(l) || l.Contains(Person) || l.Contains('\\') || l.Contains('/')); }
        finally { _d.Dispose(); }
    }

    UsageStore Make(WriteGate? gate = null) => new(At(""), new SafeFile(gate ?? WriteGate.Scratch(_d.Path)), Days, _log.Add);
    string At(string name) => Path.Combine(_d.Path, "usage", name);
    void Put(string name, string text) => _d.Write(Path.Combine("usage", name), text);
    string Text(string name) => File.ReadAllText(At(name));
    string[] Names() => Directory.Exists(At("")) ? Directory.GetFileSystemEntries(At("")).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal).ToArray() : [];
    string Everything() => string.Concat(Directory.GetFiles(_d.Path, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
    FileStream Hold(string name, FileShare share = FileShare.Read) => new(At(name), FileMode.Open, FileAccess.Read, share);

    static PowerBucket B(long t, bool apps = true) => new(t, 300) {
        Pkg = 8000, Cores = 5000, Gfx = 1000, Rest = 2000, Ac = true, Pct = 80, PerApp = apps,
        Apps = apps ? [new("alpha.exe", "Example App", 3000, 0.4), new("windows", "Windows", 500, 0.1)] : [],
    };
    static string Line(long t, bool apps = true) => B(t, apps).ToJson() + "\n";
    /// A line from before the per-app rule: app rows and no perApp.
    static string Old(long t) => Line(t).Replace("\"perApp\":true,", "");
    static UsageEvent Fg(string file) => new("fg") { Pid = 10, File = file, Path = @"C:\Users\" + Person + @"\" + file, Desc = "Example App", Cls = Title };
    ScreenTime Counting(long from, long to, string file = "alpha.exe")
    {
        var st = new ScreenTime(Days, _s.LoadScreentime());
        st.Apply(Fg(file), from);
        st.Settle(to, 0);
        return st;
    }

    // ---- the privacy rules ------------------------------------------------------------------------------------------------------

    [Fact]
    public void Privacy_no_program_path_ever_reaches_a_file()
    {
        Assert.Null(_s.SaveScreentime(Counting(T(18, 9), T(18, 10)).Data));
        PowerSample At1(long t, double secs) { var s = PowerShareTests.Sample(t, secs); return s with { Snap = s.Snap with { Procs = s.Snap.Procs.Select(p => p with { Path = @"C:\Users\" + Person + @"\" + p.File }).ToArray() } }; }
        var b = PowerHistory.MakeBucket(At1(T(18, 10), 0), At1(T(18, 10, 5), 300), new(PerApp: true)).Bucket!;
        Assert.Null(_s.AppendBucket(b, Now));
        Assert.Equal([Today, "screentime.json"], Names());
        string all = Everything();
        Assert.Contains("alpha.exe", all);
        Assert.Contains("beta.exe", all);
        Assert.DoesNotContain(Person, all);
        Assert.DoesNotContain(@"\", all);
        // and one that an older version stored leaves the disk on the first read
        Put("screentime.json", """{"v":1,"apps":{"c:\\users\\sample person\\alpha.exe":{"name":"Example App","file":"C:\\Users\\Sample Person\\alpha.exe"}},"days":{"2026-11-18":{"apps":{"c:\\users\\sample person\\alpha.exe":60},"hours":[]}}}""");
        Put(Yesterday, Line(T(17, 9)).Replace("\"alpha.exe\"", @"""c:\\users\\sample person\\alpha.exe"""));
        _s.Reset();
        Assert.Equal(60, _s.LoadScreentime().Days["2026-11-18"].Apps["alpha.exe"]);
        Assert.Equal("alpha.exe", _s.Buckets(Now)[0].Apps[0].Key);
        Assert.DoesNotContain("sample person", Everything(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Privacy_no_window_title_ever_reaches_a_file()
    {
        Assert.Null(_s.SaveScreentime(Counting(T(18, 9), T(18, 10)).Data));
        PowerSample At1(long t, double secs) { var s = PowerShareTests.Sample(t, secs); return s with { Snap = s.Snap with { Procs = s.Snap.Procs.Select(p => p with { Title = Title }).ToArray() } }; }
        Assert.Null(_s.AppendBucket(PowerHistory.MakeBucket(At1(T(18, 10), 0), At1(T(18, 10, 5), 300), new(PerApp: true)).Bucket!, Now));
        Assert.DoesNotContain(Title, Everything());
        Put("screentime.json", $$$"""{"v":1,"apps":{"alpha.exe":{"name":"Example App","file":"alpha.exe","title":"{{{Title}}}"}},"days":{}}""");
        _s.LoadScreentime();
        Assert.DoesNotContain(Title, Everything());
        Assert.Contains("alpha.exe", Text("screentime.json"));
    }

    [Fact]
    public void Privacy_power_rows_name_apps_only_while_Screen_time_is_on()
    {
        var a = PowerShareTests.Sample(T(18, 10)); var b = PowerShareTests.Sample(T(18, 10, 5), 300);
        Assert.Null(_s.AppendBucket(PowerHistory.MakeBucket(a, b, new(PerApp: false)).Bucket!, Now));
        Assert.DoesNotMatch(Exe, Text(Today));
        Assert.Contains("\"perApp\":false,\"apps\":[]", Text(Today));
        Assert.Null(_s.AppendBucket(PowerHistory.MakeBucket(a, b, new(PerApp: true)).Bucket!, Now));
        Assert.Matches(Exe, Text(Today));
    }

    [Fact]
    public void Privacy_turning_Screen_time_off_strips_the_app_rows_from_every_kept_file_and_copy()
    {
        Put(First, Line(T(16, 9)) + Old(T(16, 10)));
        Put(Yesterday, Line(T(17, 9), apps: false));
        Put(Today, Line(T(18, 9)) + Line(T(18, 10)));
        foreach (string n in new[] { Today + ".tmp", Yesterday + ".bad", "power-backup.txt" }) Put(n, "alpha.exe");
        Put(Path.Combine("power-old", "alpha.txt"), "alpha.exe");
        string untouched = Text(Yesterday);
        Assert.Equal(5, _s.Buckets(Now).Count);
        Assert.Contains(_s.Buckets(Now), b => b.PerApp);

        Assert.Null(_s.StripPower());
        Assert.Equal([First, Yesterday, Today], Names());
        Assert.DoesNotMatch(Exe, Everything());
        Assert.Equal(untouched, Text(Yesterday));
        Assert.Equal(Line(T(18, 9), apps: false) + Line(T(18, 10), apps: false), Text(Today));       // the totals stay
        Assert.All(_s.Buckets(Now), b => Assert.True(!b.PerApp && b.Apps.Count == 0 && b.Pkg == 8000));
        _s.Reset();
        Assert.Equal(5, _s.Buckets(Now).Count);
        Assert.Empty(_s.Notes);
    }

    [Fact]
    public void Privacy_Clear_really_deletes_screen_time_and_every_copy()
    {
        Assert.Null(_s.SaveScreentime(Counting(T(17, 9), T(17, 10)).Data));
        foreach (string n in new[] { "screentime.json.tmp", "screentime.json.bad", "screentime-backup.json", Today }) Put(n, "x");
        Put(Path.Combine("screentime-old", "a.json"), "x");
        Assert.Null(_s.ClearScreentime());
        Assert.Equal([Today], Names());                                                              // deleted, not moved; power is the other button
        Assert.True(_s.LoadScreentime().IsEmpty);
        Assert.Null(_s.ClearScreentime());
        Assert.Null(_s.SaveScreentime(new()));                                                       // nothing recorded = no file
        Assert.Equal([Today], Names());
    }

    [Fact]
    public void Privacy_Clear_really_deletes_power_history_and_every_copy()
    {
        Assert.Null(_s.AppendBucket(B(T(18, 9)), Now));
        foreach (string n in new[] { Today + ".tmp", Today + ".bad", "power-2026-01-01.jsonl", "Power backup.txt", "screentime.json" }) Put(n, "x");
        Assert.True(_s.HasPower());
        Assert.Null(_s.ClearPower());
        Assert.Equal(["screentime.json"], Names());
        Assert.False(_s.HasPower());
        Assert.Empty(_s.Buckets(Now));
        _s.Reset();
        Assert.Empty(_s.Buckets(Now));
        Assert.Null(_s.ClearPower());
    }

    [Fact]
    public void Privacy_screen_time_is_kept_30_days()
    {
        Assert.Equal(30, ScreenTime.KeepDays);
        var st = new ScreenTime(Days);
        foreach (long day in new[] { Days.Ms(new DateTime(2026, 10, 19, 9, 0, 0)), Days.Ms(new DateTime(2026, 10, 20, 9, 0, 0)), T(18, 9) }) { st.Apply(Fg("alpha.exe"), day); st.Apply(new("shell"), day + 60_000); }
        st.Prune(Now);
        Assert.Null(_s.SaveScreentime(st.Data));
        Assert.Equal(["2026-10-20", "2026-11-18"], _s.LoadScreentime().Days.Keys.Order());
        // a kept damaged copy is history too: gone 30 days after it was last written
        foreach (string n in new[] { "screentime.json.bad", "screentime-2.bad" }) Put(n, "x");
        File.SetLastWriteTimeUtc(At("screentime.json.bad"), DateTimeOffset.FromUnixTimeMilliseconds(Now - 31 * 86_400_000L).UtcDateTime);
        File.SetLastWriteTimeUtc(At("screentime-2.bad"), DateTimeOffset.FromUnixTimeMilliseconds(Now - 29 * 86_400_000L).UtcDateTime);
        Assert.Equal(1, _s.Prune(Now));
        Assert.Equal(["screentime-2.bad", "screentime.json"], Names());
    }

    [Fact]
    public void Privacy_power_use_is_kept_3_days()
    {
        Assert.Equal(3, UsageStore.PowerKeepDays);
        foreach (string n in new[] { "power-2026-11-15.jsonl", "power-2026-11-15.jsonl.bad", "power-2026-11-14.jsonl.tmp", "power-2025-12-31.jsonl" }) Put(n, Line(T(15, 9)));
        Put(First, Line(T(16, 9))); Put(Yesterday, Line(T(17, 9))); Put(Today, Line(T(18, 9)));
        Assert.Equal(3, _s.Buckets(Now).Count);                                                      // and an older day is never shown
        Assert.Equal(4, _s.Prune(Now));
        Assert.Equal([First, Yesterday, Today], Names());
        Assert.Equal(3, _s.Buckets(Now).Count);
        Assert.Equal(1, _s.Prune(T(19, 0, 1)));                                                      // the next day: the oldest goes, in memory too
        Assert.Equal([T(17, 9), T(18, 9)], _s.Buckets(T(19, 0, 1)).Select(b => (long)b.T));
        Assert.Empty(_s.Notes);
    }

    // ---- three faults of the old code, done right --------------------------------------------------------------------------------

    [Fact]
    public void Strip_lists_a_file_it_could_not_read_and_does_it_the_next_time()
    {
        Put(Today, Line(T(18, 9)));
        Put(Yesterday, Line(T(17, 9)));
        using (Hold(Today, FileShare.None)) {
            string? said = _s.StripPower();
            Assert.Equal("Power history still names apps: " + Today + " (EBUSY); it is tried again at the next change and every 24 hours", said);
            Assert.Contains(said, _s.Notes);
            Assert.DoesNotMatch(Exe, Text(Yesterday));                                                // the others are done all the same
        }
        Assert.Matches(Exe, Text(Today));
        Assert.Null(_s.StripPower());
        Assert.DoesNotMatch(Exe, Text(Today));
        Assert.Empty(_s.Notes);
    }

    [Fact]
    public void Strip_lists_a_file_with_old_lines_that_could_not_be_written_back_and_does_it_the_next_time()
    {
        Put(Today, Old(T(18, 9)));
        using (Hold(Today)) {
            string? said = _s.StripPower();
            Assert.StartsWith("Power history still names apps: " + Today + " (", said);
            Assert.Contains(said, _s.Notes);
        }
        Assert.Matches(Exe, Text(Today));
        Assert.False(File.Exists(At(Today + ".tmp")));                                                // no half-done copy either
        Assert.Null(_s.StripPower());
        Assert.Equal(Line(T(18, 9), apps: false), Text(Today));
        Assert.Empty(_s.Notes);
    }

    [Fact]
    public void Migrate_goes_on_after_a_copy_that_could_not_be_deleted_and_then_reports_it()
    {
        foreach (string n in new[] { First + ".bad", Yesterday + ".bad", Today + ".bad", Today + ".tmp" }) Put(n, Old(T(16, 9)));
        Put(Today, Old(T(18, 9)));
        using (Hold(First + ".bad")) {
            string? said = _s.Migrate(Now);
            Assert.Equal("Power history: old copies could not be deleted (" + First + ".bad (EBUSY))", said);
            Assert.Contains(said, _s.Notes);
            Assert.Equal([First + ".bad", Today], Names());
            Assert.Equal(Line(T(18, 9), apps: false), Text(Today));
        }
        Assert.Null(_s.Migrate(Now));
        Assert.Equal([Today], Names());
        Assert.Empty(_s.Notes);
    }

    [Fact]
    public void A_good_save_takes_the_could_not_be_saved_note_away()
    {
        var data = Counting(T(18, 9), T(18, 10)).Data;
        Assert.Null(_s.SaveScreentime(data));
        using (Hold("screentime.json")) {
            string? said = _s.SaveScreentime(data);
            Assert.StartsWith("Screen time could not be saved (", said);
            Assert.EndsWith("); it keeps counting and tries again in 5 minutes", said);
            Assert.Equal([said!], _s.Notes);
        }
        Assert.Null(_s.SaveScreentime(data));
        Assert.Empty(_s.Notes);
        Assert.Equal(["screentime.json"], Names());
    }

    // ---- the rest of the store ---------------------------------------------------------------------------------------------------

    [Fact]
    public void What_the_Electron_Mantle_wrote_carries_on()
    {
        string screen = """{"v":1,"apps":{"alpha.exe":{"name":"Example App","file":"alpha.exe","icon":null}},"days":{"2026-11-17":{"apps":{"alpha.exe":600.5},"hours":[0,0,0,0,0,0,0,0,0,600.5,0,0,0,0,0,0,0,0,0,0,0,0,0,0]}}}""";
        Put("screentime.json", screen);
        Put(Today, Line(T(18, 9)));
        var data = _s.LoadScreentime();
        Assert.Equal(screen, Text("screentime.json"));                                               // nothing to mend = not written
        Assert.Null(_s.SaveScreentime(data));
        Assert.Equal(screen, Text("screentime.json"));
        Assert.Null(_s.AppendBucket(B(T(18, 10)), Now));
        Assert.Equal(Line(T(18, 9)) + Line(T(18, 10)), Text(Today));
        Assert.Equal([T(18, 9), T(18, 10)], _s.Buckets(Now).Select(b => (long)b.T));
        Assert.Equal([Today, "screentime.json"], Names());
    }

    [Theory]
    [InlineData("{broken", "is damaged (not valid JSON)")]
    [InlineData("{\"v\":2}", "is not usable (it is version 2, not 1)")]
    [InlineData("""{"v":1,"apps":{},"days":{"C:\\Users\\Sample\\a":{}}}""", "is not usable (its day \"<a path>\" is not readable)")]
    public void A_damaged_record_is_kept_as_bad_over_an_older_one_and_the_note_says_so(string text, string why)
    {
        Put("screentime.json", text);
        Put("screentime.json.bad", "older");
        Assert.True(_s.LoadScreentime().IsEmpty);
        Assert.Equal(["screentime.json.bad"], Names());
        Assert.Equal(text, Text("screentime.json.bad"));
        Assert.Equal(["Screen time history started fresh: screentime.json " + why + "; it was kept as screentime.json.bad"], _s.Notes);
        Assert.Equal(_s.Notes, _log);
        Assert.Null(_s.SaveScreentime(Counting(T(18, 9), T(18, 10)).Data));
        Assert.Null(_s.ClearScreentime());
        Assert.Empty(Names());
        Assert.Empty(_s.Notes);                                                                      // the copy it speaks of is gone
    }

    [Fact]
    public void A_record_that_can_be_neither_read_nor_moved_is_never_written_over()
    {
        var data = Counting(T(18, 9), T(18, 10)).Data;
        Put("screentime.json", "{broken");
        using (Hold("screentime.json")) Assert.True(_s.LoadScreentime().IsEmpty);
        Assert.StartsWith("Screen time is not saved: screentime.json could not be moved aside", _s.SaveScreentime(data));
        Assert.Equal("{broken", Text("screentime.json"));
        Assert.Null(_s.ClearScreentime());                                                           // Clear history frees it
        Assert.Empty(_s.Notes);
        Assert.Null(_s.SaveScreentime(data));
    }

    [Fact]
    public void A_file_far_too_big_is_not_read()
    {
        Put("screentime.json", new string(' ', 9 * 1024 * 1024));
        Put(Today, new string(' ', 9 * 1024 * 1024));
        Assert.True(_s.LoadScreentime().IsEmpty);
        Assert.Empty(_s.Buckets(Now));
        Assert.Equal(["screentime.json.bad"], Names());
        Assert.Contains(_s.Notes, n => n.Contains("screentime.json is 9.0 MB, far more than screen time ever needs"));
        Assert.Contains("Power history for 2026-11-18 was not used: " + Today + " is too big; it was deleted", _s.Notes);
    }

    [Fact]
    public void Damaged_power_lines_are_deleted_and_the_good_ones_stay()
    {
        Put(Today, Line(T(18, 9)) + "{\"t\":1,alpha.exe\n" + "\r\n" + "{\"t\":\"\\ud800\"}\n" + Line(T(18, 10)).TrimEnd());
        Put(Yesterday, "alpha.exe torn");
        Assert.Equal(2, _s.Buckets(Now).Count);
        Assert.Equal([Today], Names());                                                              // no .bad copy: it could name apps
        Assert.Equal(Line(T(18, 9)) + Line(T(18, 10)), Text(Today));
        Assert.Equal(["Power history for 2026-11-17: 1 damaged line was deleted", "Power history for 2026-11-18: 2 damaged lines were deleted"], _s.Notes);
    }

    [Fact]
    public void A_bucket_goes_to_the_local_date_it_started_on()
    {
        Assert.Null(_s.AppendBucket(B(T(17, 23, 58)), T(18, 0, 3)));
        Assert.Equal([Yesterday], Names());
    }

    [Fact]
    public void A_bucket_that_cannot_be_saved_is_still_shown_and_the_note_says_so()
    {
        Put(Today, Line(T(18, 9)));
        Assert.Single(_s.Buckets(Now));
        using (Hold(Today)) Assert.Equal("Power history could not be saved (EBUSY); this session's readings are kept in memory only", _s.AppendBucket(B(T(18, 10)), Now));
        Assert.Equal(2, _s.Buckets(Now).Count);
        Assert.Equal(Line(T(18, 9)), Text(Today));
    }

    [Fact]
    public void A_clear_or_a_prune_that_leaves_something_says_what_and_the_rest_is_gone()
    {
        foreach (string n in new[] { "power-2026-11-01.jsonl", Yesterday, Today, "screentime.json", "screentime.json.bad" }) Put(n, Line(T(18, 9)));
        using (Hold("power-2026-11-01.jsonl"))
        using (Hold("screentime.json")) {
            Assert.Equal(0, _s.Prune(Now));
            Assert.Equal(["History past its days could not be deleted yet: power-2026-11-01.jsonl (EBUSY); it is tried again every 24 hours"], _s.Notes);
            Assert.Equal("Power history was not fully deleted: power-2026-11-01.jsonl (EBUSY) could not be removed; try again", _s.ClearPower());
            Assert.Equal("Screen time history was not fully deleted: screentime.json (EBUSY) could not be removed; try Clear history again", _s.ClearScreentime());
            Assert.Equal(["power-2026-11-01.jsonl", "screentime.json"], Names());
        }
        Assert.Equal(1, _s.Prune(Now));
        Assert.Null(_s.ClearPower());
        Assert.Null(_s.ClearScreentime());
        Assert.Empty(Names());
        Assert.Empty(_s.Notes);
    }

    [Fact]
    public void With_a_refusing_gate_nothing_on_disk_changes_and_every_call_says_why()
    {
        foreach (string n in new[] { "power-2026-11-01.jsonl", Today, Today + ".bad", "screentime.json.bad" }) Put(n, Old(T(18, 9)));
        Put("screentime.json", "{broken");
        var before = Names().ToDictionary(n => n, Text);
        var s = Make(WriteGate.Never("closed for the test"));
        Assert.True(s.LoadScreentime().IsEmpty);
        Assert.NotNull(s.SaveScreentime(new()));
        foreach (string? said in new[] { s.ClearScreentime(), s.ClearPower(), s.StripPower(), s.Migrate(Now), s.AppendBucket(B(T(18, 10)), Now) })
            Assert.Contains("closed for the test", said);
        Assert.Equal(0, s.Prune(Now));
        Assert.Equal(before, Names().ToDictionary(n => n, Text));
    }

    [Fact]
    public void With_no_folder_yet_nothing_is_wrong_and_none_is_made_before_the_first_write()
    {
        Assert.True(_s.LoadScreentime().IsEmpty);
        Assert.Equal((null, null, null, null), (_s.Migrate(Now), _s.StripPower(), _s.ClearPower(), _s.ClearScreentime()));
        Assert.Null(_s.SaveScreentime(new()));
        Assert.Equal((0, 0, false), (_s.Prune(Now), _s.Buckets(Now).Count, _s.HasPower()));
        Assert.Empty(_s.Notes);
        Assert.False(Directory.Exists(At("")));
        Assert.Null(_s.AppendBucket(B(T(18, 9)), Now));
        Assert.Equal([Today], Names());
    }
}

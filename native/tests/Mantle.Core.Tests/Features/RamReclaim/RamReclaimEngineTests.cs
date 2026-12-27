using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Data;
using Mantle.Core.Features.RamReclaim;
using Mantle.Core.Features.TaskManager;
using Xunit;
using static Mantle.Core.Tests.Features.RamReclaim.RamBench;

namespace Mantle.Core.Tests.Features.RamReclaim;

/// <summary>The record / apply / undo rules (lib/features/ramreclaim.test.js, part 1), over a registry in memory.</summary>
public class RamReclaimEngineTests
{
    [Fact]
    public void The_original_is_recorded_before_the_change_once_and_quitting_puts_it_back()
    {
        using var b = new RamBench();
        b.Reg[W] = 1;
        JsonObject? seen = null;
        b.Reg.OnWrite = () => seen ??= b.Entry(W);
        var r = b.Engine();
        var o = r.Sync(Both);
        Assert.True(RamJournal.True(seen!, "existed"));
        Assert.Equal(1u, DataOf(seen));
        Assert.Equal(("applied", "applied"), (o[W].State, o[S].State));
        Assert.Equal((0u, 0u), (b.Reg[W], b.Reg[S]));
        Assert.False(RamJournal.True(b.Entry(S)!, "existed"));
        Assert.False(b.Reg.Has(L));
        Assert.Null(b.Entry(L));
        int n = b.Reg.Writes.Count;
        r.Sync(Both);
        var again = b.Engine();   // a crash: nothing remembered but the record
        again.Sync(Both);
        Assert.Equal(n, b.Reg.Writes.Count);
        Assert.Equal(1u, DataOf(b.Entry(W)));
        Assert.True(again.UndoAll(false).Ok);
        Assert.Equal(1u, b.Reg[W]);
        Assert.False(b.Reg.Has(S));
        Assert.Empty(b.Entries);
        n = b.Reg.Writes.Count;
        Assert.True(again.UndoAll(false).Ok);
        Assert.Equal(n, b.Reg.Writes.Count);
    }

    [Fact]
    public void A_value_Windows_already_had_off_is_neither_recorded_nor_undone()
    {
        using var b = new RamBench();
        b.Reg[W] = 0;
        var r = b.Engine();
        Assert.Equal("already", r.Sync(Set(W))[W].State);
        Assert.Empty(b.Entries);
        r.UndoAll(false);
        Assert.Empty(b.Reg.Writes);
        Assert.Equal(0u, b.Reg[W]);
    }

    [Fact]
    public void One_piece_goes_off_and_on_the_feature_off_puts_all_back_and_a_listed_piece_is_never_switched()
    {
        using var b = new RamBench();
        b.Reg[W] = 1; b.Reg[L] = 1;
        var r = b.Engine();
        r.Sync(Set(W, L));
        Assert.Equal("off", r.Set(L, false).State);
        Assert.Equal(1u, b.Reg[L]);
        Assert.Null(b.Entry(L));
        Assert.Equal("applied", r.Set(L, true).State);
        Assert.Equal(1u, DataOf(b.Entry(L)));
        r.Sync(Set());
        Assert.Equal((1u, 1u), (b.Reg[W], b.Reg[L]));
        Assert.Empty(b.Entries);
        int n = b.Reg.Writes.Count;
        foreach (var p in RamPieces.All.Where(p => !p.IsSwitch)) Assert.Equal("error", r.Set(p.Id, true).State);
        Assert.Equal(n, b.Reg.Writes.Count);
    }

    [Fact]
    public void The_end_of_the_session_keeps_the_sign_in_pieces_off_and_the_next_start_writes_nothing()
    {
        using var b = new RamBench();
        b.Reg[W] = 1;
        b.Engine().Sync(Both);
        int n = b.Reg.Writes.Count;
        var ended = b.Engine();
        var end = ended.UndoAll(true);
        Assert.True(end.Ok);
        Assert.Equal("Kept off through the sign-out so Windows skips it at sign-in", ended.NoteOf(W)!.Reason);
        Assert.Equal((0u, 0u), (b.Reg[W], b.Reg[S]));
        Assert.All(Both, id => Assert.NotNull(b.Entry(id)!["keptForSignOut"]));
        Assert.True(b.Engine().Status(Both, true).Rows.First(x => x.Id == W).KeptForSignOut);
        Assert.Equal("applied", b.Engine().Sync(Both)[W].State);
        Assert.Equal(n, b.Reg.Writes.Count);
        Assert.Equal(1u, DataOf(b.Entry(W)));
        Assert.Null(b.Entry(W)!["keptForSignOut"]);
        b.Engine().Sync(Set(S));   // turned off while Mantle was away
        Assert.Equal((1u, 0u), (b.Reg[W], b.Reg[S]));
    }

    [Fact]
    public void A_change_from_outside_is_shown_and_never_written_over_by_an_undo()
    {
        using var b = new RamBench();
        b.Reg[W] = 1;
        var r = b.Engine();
        r.Sync(Set(W));
        b.Reg[W] = 5;
        int n = b.Reg.Writes.Count;
        var drift = r.Status(Set(W), true).Rows[0];
        Assert.Equal(("drift", "Windows turned this back on. Mantle turns it off again at its next start, or switch it off and on here"), (drift.State, drift.Reason));
        Assert.Equal(n, b.Reg.Writes.Count);
        var off = r.Set(W, false);
        Assert.Contains("outside Mantle", off.Reason);
        Assert.Equal(5u, b.Reg[W]);
        Assert.Null(b.Entry(W));
        r.Set(W, true);
        Assert.Equal(5u, DataOf(b.Entry(W)));
        b.Reg[W] = 1;   // a Windows update put it back
        var o = r.Sync(Set(W))[W];
        Assert.Equal("Windows had turned this back on; Mantle turned it off again", o.Reason);
        Assert.Equal(0u, b.Reg[W]);
        Assert.Equal(5u, DataOf(b.Entry(W)));
    }

    [Fact]
    public void Every_failure_says_why_and_loses_nothing()
    {
        using var b = new RamBench();
        b.Reg[W] = 1;
        b.Reg.WriteFails = "Windows refused the change (access is denied)";
        var r = b.Engine();
        var o = r.Sync(Set(W))[W];
        Assert.Equal("error", o.State);
        Assert.Contains("access is denied", o.Reason);
        Assert.Null(b.Entry(W));
        Assert.Equal("error", r.Status(Set(W), true).Rows[0].State);
        b.Reg.WriteFails = null;

        o = b.Engine(journal: new FullDisk()).Sync(Set(W))[W];
        Assert.Contains("could not write its undo record", o.Reason);
        Assert.Contains("the disk is full", o.Reason);
        b.Reg.ReadFails = "Windows would not say what it is set to (access is denied)";
        Assert.Equal("error", b.Engine().Sync(Set(W))[W].State);
        b.Reg.ReadFails = null;
        Assert.Empty(b.Reg.Writes);
        Assert.Equal(1u, b.Reg[W]);

        r.Sync(Set(W));
        b.Reg.WriteFails = "Windows refused the change (busy)";
        var end = r.UndoAll(false);
        Assert.False(end.Ok);
        Assert.Contains("busy", end.Reason);
        Assert.Equal(1u, DataOf(b.Entry(W)));
        b.Reg.WriteFails = null;
        Assert.True(r.UndoAll(false).Ok);
        Assert.Equal(1u, b.Reg[W]);
        Assert.Empty(b.Entries);
    }

    sealed class FullDisk : IRamJournal
    {
        public JsonObject Load() => new();
        public void Save(JsonObject entries) => throw new RamRefused("the disk is full");
    }

    [Fact]
    public void A_registry_that_does_not_keep_the_change_is_an_error_and_the_original_stays_recorded_if_it_moved()
    {
        using var b = new RamBench();
        b.Reg[W] = 1;
        var o = b.Engine(reg: new Deaf(b.Reg)).Sync(Set(W))[W];
        Assert.Equal(("error", "Windows did not keep the change"), (o.State, o.Reason));
        Assert.Empty(b.Entries);
        b.Engine().Sync(Set(W));
        b.Reg[W] = 1;   // put back by Windows, which now also ignores the write
        Assert.Equal("error", b.Engine(reg: new Deaf(b.Reg)).Sync(Set(W))[W].State);
        Assert.Equal(1u, DataOf(b.Entry(W)));
    }

    sealed class Deaf(FakeRam inner) : IRamRegistry
    {
        public RamValue Read(string hive, string key, string name) => inner.Read(hive, key, name);
        public string? Write(string hive, string key, string name, string type, uint data) => null;
        public string? Remove(string hive, string key, string name) => null;
    }

    [Fact]
    public void A_value_that_is_not_a_number_is_left_alone()
    {
        using var b = new RamBench();
        b.Reg[W] = null;   // there, but not a DWORD
        Assert.Equal("error", b.Engine().Sync(Set(W))[W].State);
        Assert.Empty(b.Reg.Writes);
        Assert.Empty(b.Entries);
    }

    [Fact]
    public void A_record_for_anything_off_the_table_is_never_acted_on_and_never_thrown_away()
    {
        using var b = new RamBench();
        b.Reg[W] = 1;
        JsonObject E(string hive, string key, string name) => new() { ["hive"] = hive, ["key"] = key, ["name"] = name, ["type"] = "REG_DWORD", ["existed"] = false, ["data"] = null, ["target"] = 1 };
        b.Journal.Save(new() { ["evil"] = E("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Run", "Bad"), [W] = E("HKLM", RamPieces.ById(W)!.Key, "IsPrelaunchEnabled") });
        var r = b.Engine();
        r.Sync(Set());
        Assert.Equal("error", r.Sync(Set(W))[W].State);
        r.UndoAll(false);
        Assert.Empty(b.Reg.Writes);
        Assert.NotNull(b.Entry("evil"));
        Assert.NotNull(b.Entry(W));
    }

    [Fact]
    public void The_door_refuses_everything_but_the_three_values()
    {
        var reg = new FakeRam();
        var g = new RamGuard(reg);
        var w = RamPieces.ById(W)!;
        Assert.NotNull(g.Write("HKLM", w.Key, w.Name, w.Type, 0));
        Assert.NotNull(g.Write("HKCU", w.Key, w.Name, "REG_SZ", 0));
        Assert.NotNull(g.Write("HKCU", w.Key, "Other", w.Type, 0));
        Assert.NotNull(g.Remove("HKCU", w.Key + @"\Sub", w.Name));
        Assert.False(g.Read("HKCU", @"Software\Other", w.Name).Ok);
        Assert.Equal(0, reg.Reads);
        Assert.Empty(reg.Writes);
        Assert.Null(g.Write("HKCU", w.Key, w.Name, w.Type, 0));
        Assert.Single(reg.Writes);
    }

    [Fact]
    public void The_table_is_safe_by_shape()
    {
        Assert.Equal(new[] { W, S, L }, RamPieces.Switches.Select(p => p.Id));
        Assert.All(RamPieces.Switches, p => { Assert.Equal(("HKCU", "REG_DWORD"), (p.Hive, p.Type)); Assert.DoesNotContain("policies", p.Key, StringComparison.OrdinalIgnoreCase); Assert.False(p.Admin); Assert.NotNull(p.Breaks); });
        Assert.All(RamPieces.All.Where(p => !p.IsSwitch), p => { Assert.False(p.DefaultOn); Assert.True(p.Why != null || p.Kind == "kept"); });
        Assert.Equal(new[] { W, S }, RamPieces.All.Where(p => p.DefaultOn).Select(p => p.Id));
        Assert.Equal(3, RamPieces.AllowList.Count());
    }

    [Fact]
    public void A_test_run_writes_nothing_and_its_record_never_makes_a_live_run_write()
    {
        using var b = new RamBench();
        b.Reg[W] = 1;
        var dry = new DryRamRegistry(b.Reg);
        Assert.Equal("applied", b.Engine(dry: true, reg: dry).Sync(Both)[W].State);
        Assert.Empty(b.Reg.Writes);
        Assert.Equal(2, dry.Writes.Count);
        Assert.True(RamJournal.True(b.Entry(W)!, "dryRun"));
        b.Reg[W] = 0;   // Windows' own value now
        Assert.True(b.Engine().UndoAll(false).Ok);
        Assert.Empty(b.Reg.Writes);
        Assert.Equal(0u, b.Reg[W]);
        Assert.Empty(b.Entries);
    }

    [Fact]
    public void A_test_run_leaves_a_live_record_as_it_is()
    {
        using var b = new RamBench();
        b.Dir.WriteLikeElectron(RamBench.File, Electron());
        var before = System.IO.File.ReadAllText(b.Journal.Path);
        var r = b.Engine(dry: true, reg: new DryRamRegistry());
        r.Sync(Set());
        r.UndoAll(true);
        r.UndoAll(false);
        Assert.Equal(before, System.IO.File.ReadAllText(b.Journal.Path));
    }

    [Fact]
    public void While_another_shell_runs_nothing_in_Windows_changes_on_any_road()
    {
        using var b = new RamBench();
        b.Reg[W] = 1;
        b.Engine().Sync(Set(W));
        int n = b.Reg.Writes.Count;
        const string no = "another Mantle is running";
        var r = b.Engine(mayChange: () => no);
        Assert.Contains(no, r.UndoAll(false).Reason);
        Assert.Contains(no, r.Set(W, false).Reason);
        b.Reg[W] = 1;
        Assert.Equal(no, r.Sync(Set(W))[W].Reason);
        Assert.Equal(no, r.Set(L, true).Reason);
        Assert.Equal(n, b.Reg.Writes.Count);
        Assert.Equal(1u, DataOf(b.Entry(W)));
        Assert.Null(b.Entry(L));
    }

    [Fact]
    public void An_unreadable_record_changes_nothing_and_is_kept_byte_for_byte()
    {
        foreach (var bad in new[] { "{ \"v\": 1, \"entr", "[]", "{\"v\":1,\"entries\":[1]}", "" })
        {
            using var b = new RamBench();
            b.Reg[W] = 1;
            b.Dir.Write(RamBench.File, bad);
            var r = b.Engine();
            Assert.Contains("could not read its undo record", r.Sync(Both)[W].Reason);
            Assert.False(r.UndoAll(false).Ok);
            Assert.NotNull(r.Status(Both, true).JournalError);
            Assert.Empty(b.Reg.Writes);
            Assert.Equal(bad, System.IO.File.ReadAllText(b.Journal.Path));
        }
    }

    static TaskProc P(int pid, int ppid, string file, long mb, string created) => new(pid, ppid, created, file, null, null, 1, mb * TaskMgrCore.Mb, 0, 0, 0, null);

    [Fact]
    public void Memory_is_the_piece_and_every_process_under_it_but_not_a_reused_parent_number()
    {
        // FILETIMEs of today have 18 digits; a shorter one is older even though its text sorts later
        TaskProc[] procs = [P(10, 1, "searchhost.EXE", 30, "134000000000000100"), P(11, 10, "msedgewebview2.exe", 40, "134000000000000200"),
            P(12, 11, "msedgewebview2.exe", 20, "134000000000000300"), P(13, 10, "other.exe", 500, "99900000000000000"), P(20, 1, "Widgets.exe", 3, "134000000000000100")];
        Assert.Equal(new RamUse(true, 3, 90), RamMemory.Of(procs, RamPieces.ById("search-window")!));
        Assert.Equal(new RamUse(true, 1, 3), RamMemory.Of(procs, RamPieces.ById("widgets-all")!));
        Assert.Equal(new RamUse(false, 0, 0), RamMemory.Of(procs, RamPieces.ById(L)!));
        // a loop of parents (reused numbers, no start times) ends
        Assert.Equal(2, RamMemory.Of([P(1, 2, "Widgets.exe", 1, ""), P(2, 1, "a.exe", 1, "")], RamPieces.ById(W)!).Count);
    }
}

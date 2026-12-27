using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mantle.Core.Features.RamReclaim;
using Mantle.Core.Tests.Features.Wallpapers;
using Xunit;
using static Mantle.Core.Tests.Features.RamReclaim.RamBench;

namespace Mantle.Core.Tests.Features.RamReclaim;

/// <summary>Windows' original survives a crash between any two steps, and the change from Electron Mantle to native and back.</summary>
public class RamReclaimCrashTests
{
    sealed class Died : Exception { }

    /// Mantle's life in steps: each change to the registry or the record is one; at the end of it nothing happens any more.
    sealed class Life(int steps, FakeRam reg, IRamJournal journal) : IRamRegistry, IRamJournal
    {
        int _left = steps;
        public bool Dead;
        void Step() { if (Dead || _left-- <= 0) { Dead = true; throw new Died(); } }
        public RamValue Read(string hive, string key, string name) => Dead ? throw new Died() : reg.Read(hive, key, name);
        public string? Write(string hive, string key, string name, string type, uint data) { Step(); return reg.Write(hive, key, name, type, data); }
        public string? Remove(string hive, string key, string name) { Step(); return reg.Remove(hive, key, name); }
        public JsonObject Load() => Dead ? throw new Died() : journal.Load();
        public void Save(JsonObject entries) { Step(); journal.Save(entries); }
    }

    /// Runs what Mantle did with a crash after 0, 1, 2 … steps until it lives through it; each time a fresh start must still get Windows' own values back.
    static int EveryCrash(Action<RamBench> before, Action<RamReclaimEngine> did, Action<RamBench> after)
    {
        for (int steps = 0; ; steps++)
        {
            bool dead = false;
            foreach (var straightBack in new[] { true, false })
            {
                using var b = new RamBench();
                b.Reg[W] = 1; b.Reg[L] = 7;
                before(b);
                var life = new Life(steps, b.Reg, b.Journal);
                try { did(b.Engine(reg: life, journal: life)); } catch (Died) { }
                dead = life.Dead;
                System.IO.File.WriteAllText(b.Journal.Path + ".tmp", "{ \"v\": 1, \"ent");   // a half-written save
                if (!straightBack) Assert.DoesNotContain(b.Engine().Sync(Set(W, S, L)).Values, n => n.State == "error");
                Assert.True(b.Engine().UndoAll(false).Ok);
                after(b);
                Assert.Empty(b.Entries);
            }
            if (!dead) return steps;
        }
    }

    static void Original(RamBench b)
    {
        Assert.Equal((1u, 7u), (b.Reg[W], b.Reg[L]));
        Assert.False(b.Reg.Has(S));
    }

    [Fact]
    public void A_crash_between_any_two_steps_never_loses_the_original()
    {
        void Folder(RamBench b) => Directory.CreateDirectory(Path.GetDirectoryName(b.Journal.Path)!);
        void On(RamBench b) => b.Engine().Sync(Set(W, S, L));
        void Drift(RamBench b) { On(b); b.Reg[W] = 1; }
        Assert.Equal(6, EveryCrash(Folder, e => e.Sync(Set(W, S, L)), Original));          // record + change, three times
        Assert.Equal(6, EveryCrash(On, e => e.UndoAll(false), Original));                   // change + clear, three times
        Assert.Equal(6, EveryCrash(On, e => e.Sync(Set()), Original));
        Assert.Equal(3, EveryCrash(On, e => e.UndoAll(true), Original));                    // three marks
        Assert.Equal(1, EveryCrash(Drift, e => e.Sync(Set(W, S, L)), Original));            // one re-apply
        Assert.Equal(3, EveryCrash(b => { On(b); b.Engine().UndoAll(true); }, e => e.Sync(Set(W, S, L)), Original));
        Assert.Equal(4, EveryCrash(On, e => { e.Set(L, false); e.Set(L, true); }, Original));
    }

    // ------------------------------------------------------------------ two Mantles

    [Fact]
    public void Native_writes_the_record_in_Electrons_own_bytes()
    {
        using var b = new RamBench();
        b.Reg[W] = 1;
        b.Engine().Sync(Both);
        Assert.Equal(Electron(), System.IO.File.ReadAllText(b.Journal.Path));
        Assert.Equal((byte)'{', System.IO.File.ReadAllBytes(b.Journal.Path)[0]);   // no byte order mark
    }

    [Theory]
    [InlineData("")]                                                       // Electron crashed, or was ended for the switch
    [InlineData(",\n   \"keptForSignOut\": \"2026-11-07T13:00:00.000Z\"")] // it left at sign-out, native starts at the next sign-in
    public void Native_takes_over_Electrons_record_and_Windows_original_comes_back(string extra)
    {
        foreach (var bom in new[] { "", "\uFEFF" })
        {
            using var b = new RamBench();
            b.Reg[W] = 0; b.Reg[S] = 0;   // Mantle's values, not Windows'
            b.Dir.WriteLikeElectron(RamBench.File, bom + Electron(extra));
            Assert.All(b.Engine().Sync(Both).Values.Take(2), n => Assert.Equal("applied", n.State));
            Assert.Empty(b.Reg.Writes);
            Assert.Equal(1u, DataOf(b.Entry(W)));
            Assert.False(RamJournal.True(b.Entry(S)!, "existed"));
            Assert.True(b.Engine().UndoAll(false).Ok);
            Assert.Equal(1u, b.Reg[W]);
            Assert.False(b.Reg.Has(S));
            Assert.Empty(b.Entries);
        }
    }

    [Fact]
    public void Electrons_test_record_is_dropped_and_the_real_original_recorded()
    {
        using var b = new RamBench();
        b.Reg[W] = 3;
        b.Dir.WriteLikeElectron(RamBench.File, Electron(",\n   \"dryRun\": true"));
        b.Engine().Sync(Both);
        Assert.Equal(3u, DataOf(b.Entry(W)));
        Assert.Null(b.Entry(W)!["dryRun"]);
        b.Engine().UndoAll(false);
        Assert.Equal(3u, b.Reg[W]);
    }

    [Fact]
    public void Electron_putting_things_back_under_native_is_shown_and_loses_nothing()
    {
        using var b = new RamBench();
        b.Reg[W] = 1;
        var native = b.Engine();
        native.Sync(Both);
        b.Engine().UndoAll(false);   // the other Mantle quits: same rules, same file
        Assert.Equal("off", native.Status(Both, true).Rows[0].State);
        Assert.True(native.UndoAll(false).Ok);
        Assert.Equal(1u, b.Reg[W]);
        native.Sync(Both);
        Assert.Equal(1u, DataOf(b.Entry(W)));
    }

    [Fact]
    public void A_field_this_version_does_not_know_survives()
    {
        using var b = new RamBench();
        b.Reg[W] = 0; b.Reg[S] = 0;
        b.Dir.WriteLikeElectron(RamBench.File, Electron(",\n   \"later\": \"x\""));
        b.Engine().Set(L, true);
        Assert.Equal("x", RamJournal.Str(b.Entry(W)!, "later"));
    }
}

/// <summary>tools/ramreclaim-undo.ps1 puts the pieces back without Mantle. Read as text, never run.</summary>
public class RamReclaimUndoScriptTests
{
    static string Script(string name) => System.IO.File.ReadAllText(Path.Combine(WallKit.RepoRoot(), "tools", name));

    [Fact]
    public void The_scripts_allowlist_is_the_table()
    {
        var text = Script("ramreclaim-undo.ps1").ReplaceLineEndings("\n");
        var listed = Regex.Matches(text, @"^\s+'(software\\[^']+\|[^']+)'", RegexOptions.Multiline | RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value.ToLowerInvariant()).Order();
        Assert.Equal(RamPieces.AllowList.Order(), listed);
        Assert.Contains(RamJournal.FileName, text);
    }

    [Fact]
    public void The_restore_and_the_uninstall_both_run_it()
    {
        foreach (var name in new[] { "restore-windows.ps1", "install-autostart.ps1" })
            Assert.Contains(Script(name).Split('\n'), l => !l.TrimStart().StartsWith('#') && l.Contains("ramreclaim-undo.ps1"));
    }
}

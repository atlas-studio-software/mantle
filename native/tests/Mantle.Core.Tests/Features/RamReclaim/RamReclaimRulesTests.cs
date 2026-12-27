using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.RamReclaim;
using Mantle.Core.Tests.Features.Wallpapers;
using Xunit;
using static Mantle.Core.Tests.Features.RamReclaim.RamBench;

namespace Mantle.Core.Tests.Features.RamReclaim;

/// <summary>What Electron's unit tests do not pin: its own words, records for a piece that left the table, and one step at a time.</summary>
public class RamReclaimRulesTests
{
    /// Electron's table, read as text: each piece's block between "Object.freeze({" and "})".
    static string[] ElectronBlocks()
    {
        var js = System.IO.File.ReadAllText(Path.Combine(WallKit.RepoRoot(), "lib", "features", "_ramreclaim-core.js")).ReplaceLineEndings("\n");
        int from = js.IndexOf("const PIECES = Object.freeze([", StringComparison.Ordinal), to = js.IndexOf("\n]);", from, StringComparison.Ordinal);
        return Regex.Matches(js[from..to], @"\n  Object\.freeze\(\{(.*?)\n  \}\)", RegexOptions.Singleline).Select(m => m.Groups[1].Value).ToArray();
    }

    static string? Text(string block, string field) =>
        Regex.Match(block, $@"\b{field}: '((?:[^'\\]|\\.)*)'") is { Success: true } m ? Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1") : null;
    static bool Yes(string block, string field) => Regex.IsMatch(block, $@"\b{field}: true\b");

    [Theory]
    [InlineData("widgets-prelaunch")]
    [InlineData("search-highlights")]
    [InlineData("lockscreen-widgets")]
    [InlineData("search-window")]
    [InlineData("widgets-all")]
    [InlineData("widgets-package")]
    [InlineData("start-menu")]
    public void A_piece_has_Electrons_exact_words_and_value(string id)
    {
        var blocks = ElectronBlocks();
        Assert.Equal(RamPieces.All.Select(p => p.Id), blocks.Select(b => Text(b, "id")));
        var (js, p) = (blocks.Single(b => Text(b, "id") == id), RamPieces.ById(id)!);
        Assert.Equal((Text(js, "kind"), Text(js, "label"), Text(js, "action"), Text(js, "help"), Text(js, "breaks")), (p.Kind, p.Label, p.Action, p.Help, p.Breaks));
        Assert.Equal((Text(js, "how"), Text(js, "why"), Text(js, "effect"), Text(js, "ramNote")), (p.How, p.Why, p.Effect, p.RamNote));
        Assert.Equal((Yes(js, "admin"), Yes(js, "removal"), Yes(js, "defaultOn"), Yes(js, "keepAcrossSignOut")), (p.Admin, p.Removal, p.DefaultOn, p.KeepAcrossSignOut));
        Assert.Equal(Regex.Matches(Regex.Match(js, @"\bprocs: \[([^\]]*)\]").Groups[1].Value, "'([^']+)'").Select(m => m.Groups[1].Value), p.Procs);
        if (!p.IsSwitch) { Assert.Equal((null, ""), (Text(js, "key"), p.Key)); return; }
        Assert.Equal((Text(js, "hive"), Text(js, "key"), Text(js, "name")), (p.Hive, p.Key, p.Name));
        Assert.Equal(Regex.Match(js, @"\btarget: (\d+)").Groups[1].Value, p.Target.ToString());
        Assert.Matches(@"\btype: DWORD\b", js);
    }

    [Fact]
    public void The_door_says_why()
    {
        var (g, w) = (new RamGuard(new FakeRam()), RamPieces.ById(W)!);
        Assert.Equal("Mantle only changes your own settings (HKCU), never HKLM", g.Write("HKLM", w.Key, w.Name, w.Type, 0));
        Assert.Equal("Mantle only writes number (DWORD) values", g.Write("HKCU", w.Key, w.Name, "REG_SZ", 0));
        Assert.Equal("Mantle does not change that setting", g.Remove("HKCU", w.Key, "Other"));
    }

    [Fact]
    public void A_refusal_from_Windows_is_said_without_a_path_or_a_code()
    {
        var no = new UnauthorizedAccessException(@"Access to the registry key 'HKEY_CURRENT_USER\Software\Made\Up' is denied. (0x80070005)");
        Assert.Equal("Windows refused the change (access is denied)", WindowsRamRegistry.Refused(no));
        Assert.Equal("Windows would not say what it is set to (access is denied)", WindowsRamRegistry.NotRead(no));
        Assert.Equal("Windows refused the change (Windows did not allow it)", WindowsRamRegistry.Refused(new IOException(@"C:\Made\Up")));
    }

    static JsonObject Record(string id, string name) { var p = RamPieces.ById(id)!; return new() { ["hive"] = "HKCU", ["key"] = p.Key, ["name"] = name, ["type"] = "REG_DWORD", ["existed"] = true, ["data"] = 1, ["target"] = 0, ["at"] = "2026-11-07T12:00:00.000Z" }; }

    [Fact]
    public void A_record_under_a_name_that_left_the_table_is_put_back_and_one_for_another_value_is_only_said()
    {
        using var b = new RamBench();
        b.Reg[W] = 0;
        b.Journal.Save(new() { ["old-name"] = Record(W, RamPieces.ById(W)!.Name), ["stranger"] = Record(W, "SomethingElse") });
        Assert.Equal("off", b.Engine().Sync(Set())["old-name"].State);
        Assert.Equal(1u, b.Reg[W]);
        Assert.Null(b.Entry("old-name"));
        Assert.Single(b.Reg.Writes);
        Assert.NotNull(b.Entry("stranger"));
        Assert.Contains("stranger: an undo record Mantle does not recognise was left alone", b.Log);
    }

    sealed class Deaf(FakeRam inner) : IRamRegistry
    {
        public RamValue Read(string hive, string key, string name) => inner.Read(hive, key, name);
        public string? Write(string hive, string key, string name, string type, uint data) => null;
        public string? Remove(string hive, string key, string name) => null;
    }

    [Fact]
    public void An_undo_Windows_does_not_keep_is_said_and_stays_recorded()
    {
        using var b = new RamBench();
        b.Reg[W] = 1;
        b.Engine().Sync(Set(W));
        Assert.Equal("could not be put back: Windows did not keep the change", b.Engine(reg: new Deaf(b.Reg)).UndoAll(false).Reason);
        Assert.Equal(1u, DataOf(b.Entry(W)));
        Assert.True(b.Engine().UndoAll(false).Ok);
        Assert.Equal(1u, b.Reg[W]);
    }

    [Fact]
    public async Task Two_changes_never_run_at_the_same_time()
    {
        using var b = new RamBench();
        b.Reg[W] = 1; b.Reg[L] = 1;
        int now = 0, most = 0;
        b.Reg.OnWrite = () => { int n = Interlocked.Increment(ref now); most = Math.Max(most, n); Thread.Sleep(5); Interlocked.Decrement(ref now); };
        var r = b.Engine();
        using var go = new Barrier(3);
        Task Run(Action a) => Task.Factory.StartNew(() => { go.SignalAndWait(); for (int i = 0; i < 6; i++) a(); }, TaskCreationOptions.LongRunning);
        await Task.WhenAll(Run(() => { r.Set(W, true); r.Set(W, false); }), Run(() => { r.Set(L, true); r.Set(L, false); }), Run(() => { r.Sync(Both); r.Status(Both, true); r.UndoAll(false); }));
        Assert.Equal(1, most);
        Assert.True(r.UndoAll(false).Ok);
        Assert.Equal((1u, false, 1u), (b.Reg[W], b.Reg.Has(S), b.Reg[L]));
        Assert.Empty(b.Entries);
    }
}

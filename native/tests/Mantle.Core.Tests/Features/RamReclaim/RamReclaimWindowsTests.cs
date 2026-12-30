using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using Mantle.Core.Features.RamReclaim;
using Mantle.Core.Tests.Features.Wallpapers;
using Microsoft.Win32;
using Xunit;

namespace Mantle.Core.Tests.Features.RamReclaim;

/// <summary>Windows' own registry and the undo script, on a made-up key of a cloud PC. Neither ever runs on anybody's own PC.</summary>
public class RamReclaimWindowsTests
{
    /// A key only this test knows, with a space in it like "Lock Screen"; gone at the end.
    sealed class Scratch : IDisposable
    {
        public const string Root = @"Software\MantleTest";
        readonly string _own = Root + @"\ram-" + Guid.NewGuid().ToString("N");
        public string Key(string name) => _own + @"\" + name;

        public void Put(string key, string name, object value) { using var k = Registry.CurrentUser.CreateSubKey(key, true); k.SetValue(name, value); }
        public object? Get(string key, string name) { using var k = Registry.CurrentUser.OpenSubKey(key, false); return k?.GetValue(name); }

        /// Windows says no to the user for these rights on the key, until it is lifted.
        public void Deny(string key, RegistryRights rights, bool on)
        {
            using var k = Registry.CurrentUser.OpenSubKey(key, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions | RegistryRights.ReadPermissions)!;
            var sec = k.GetAccessControl(AccessControlSections.Access);
            var rule = new RegistryAccessRule(WindowsIdentity.GetCurrent().User!, rights, AccessControlType.Deny);
            if (on) sec.AddAccessRule(rule); else sec.RemoveAccessRule(rule);
            k.SetAccessControl(sec);
        }

        public void Dispose()
        {
            Registry.CurrentUser.DeleteSubKeyTree(_own, false);
            using (var root = Registry.CurrentUser.OpenSubKey(Root, false)) if (root is null || root.SubKeyCount + root.ValueCount > 0) return;
            Registry.CurrentUser.DeleteSubKey(Root, false);
        }
    }

    [CiFact]
    public void Windows_registry_is_read_written_and_put_back_and_a_refusal_is_never_not_set_RAM_036_037()
    {
        using var s = new Scratch();
        var (reg, key) = (new WindowsRamRegistry(), s.Key("Lock Screen"));
        const string Hive = RamPieces.Hkcu, Name = "MadeUp";

        Assert.Equal(RamValue.None, reg.Read(Hive, key, Name));                  // no key
        Assert.Null(reg.Remove(Hive, key, Name));                                // nothing to remove is no error
        Assert.Null(reg.Write(Hive, key, Name, RamPieces.Dword, 0));
        Assert.Equal(new RamValue(true, 0), reg.Read(Hive, key, Name));
        Assert.Equal(0, Assert.IsType<int>(s.Get(key, Name)));                   // the key with the space, and a number
        Assert.Equal(RamValue.None, reg.Read(Hive, key, "Other"));               // the key is there, the value is not
        Assert.Null(reg.Write(Hive, key, Name, RamPieces.Dword, uint.MaxValue));
        Assert.Equal(new RamValue(true, uint.MaxValue), reg.Read(Hive, key, Name));
        s.Put(key, "Words", "1");
        Assert.Equal(new RamValue(true, null), reg.Read(Hive, key, "Words"));    // there, but no number

        const RegistryRights Both = RegistryRights.QueryValues | RegistryRights.SetValue;
        s.Deny(key, Both, true);
        try
        {
            var no = reg.Read(Hive, key, Name);
            Assert.False(no.Ok || no.Exists);
            Assert.Equal("Windows would not say what it is set to (access is denied)", no.Error);
            Assert.Equal("Windows refused the change (access is denied)", reg.Write(Hive, key, Name, RamPieces.Dword, 1));
            Assert.Equal("Windows refused the change (access is denied)", reg.Remove(Hive, key, Name));
        }
        finally { s.Deny(key, Both, false); }
        Assert.Equal(new RamValue(true, uint.MaxValue), reg.Read(Hive, key, Name));   // as it was

        Assert.Null(reg.Remove(Hive, key, Name));
        Assert.Equal(RamValue.None, reg.Read(Hive, key, Name));
        Assert.Equal("1", s.Get(key, "Words"));                                  // its neighbour stays
    }

    static (int Exit, string[] Said) Undo(string journal, bool testKeys)
    {
        var how = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(WallKit.RepoRoot(), "tools", "ramreclaim-undo.ps1"), "-Journal", journal }) how.ArgumentList.Add(a);
        if (testKeys) how.ArgumentList.Add("-AllowTestKeys");
        using var p = Process.Start(how)!;
        var said = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(60_000)) { p.Kill(); throw new TimeoutException("the undo script did not end"); }
        return (p.ExitCode, said.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray());
    }

    [CiFact]
    public void The_undo_script_puts_back_only_what_is_still_Mantles_with_no_Mantle_running_RAM_040()
    {
        using var s = new Scratch();
        using var dir = new TestDir("ram-undo");
        string journal = Path.Combine(dir.Path, "ramreclaim-journal.json"), key = s.Key("Lock Screen"), shut = s.Key("Shut");
        var entries = new JsonObject();
        void Entry(string id, string at, bool existed, int? data, bool dry = false) => entries[id] = new JsonObject
        {
            ["hive"] = "HKCU", ["key"] = at, ["name"] = id, ["type"] = "REG_DWORD", ["existed"] = existed, ["data"] = data, ["target"] = 0, ["dryRun"] = dry,
        };
        Entry("was-on", key, true, 1);
        Entry("was-absent", key, false, null);
        Entry("changed-since", key, true, 1);
        Entry("already-back", key, true, 1);
        Entry("test-run", key, true, 1, dry: true);
        Entry("refused", shut, true, 1);
        Entry("elsewhere", @"Software\MantleMadeUp", true, 1);
        foreach (var (id, now) in new[] { ("was-on", 0), ("was-absent", 0), ("changed-since", 5), ("already-back", 1), ("test-run", 0) }) s.Put(key, id, now);
        s.Put(shut, "refused", 0);

        var (exit, said) = Undo(journal, true);   // no journal at all
        Assert.Equal((0, "  windows pieces: nothing to put back"), (exit, Assert.Single(said)));
        File.WriteAllText(journal, new JsonObject { ["v"] = 1, ["entries"] = entries }.ToJsonString());
        List<string> Left() => ((JsonObject)JsonNode.Parse(File.ReadAllText(journal))!["entries"]!).Select(e => e.Key).ToList();

        // Without the switch a made-up key is off the list, like any other: nothing is written, all of it stays noted.
        (exit, said) = Undo(journal, false);
        Assert.Equal(0, exit);
        Assert.Equal(7, said.Length);
        Assert.All(said, l => Assert.Matches("^  windows pieces: [a-z-]+: not a value Mantle changes, left alone$", l));
        Assert.Equal(7, Left().Count);
        Assert.Equal(0, s.Get(key, "was-on"));

        s.Deny(shut, RegistryRights.SetValue, true);
        try { (exit, said) = Undo(journal, true); }
        finally { s.Deny(shut, RegistryRights.SetValue, false); }
        Assert.Equal(1, exit);
        Assert.Contains("  windows pieces: was-on: put back", said);
        Assert.Contains("  windows pieces: was-absent: put back", said);
        Assert.Contains("  windows pieces: changed-since: changed outside Mantle since, left as it is", said);
        Assert.Contains("  windows pieces: already-back: already as Windows had it", said);
        Assert.Contains("  windows pieces: test-run: a test run's record, nothing to put back", said);
        Assert.Contains("  windows pieces: elsewhere: not a value Mantle changes, left alone", said);
        Assert.Contains(said, l => l.StartsWith("  windows pieces: refused: could not be put back (", StringComparison.Ordinal));
        Assert.Equal(1, s.Get(key, "was-on"));
        Assert.Null(s.Get(key, "was-absent"));
        Assert.Equal(5, s.Get(key, "changed-since"));
        Assert.Equal(1, s.Get(key, "already-back"));
        Assert.Equal(0, s.Get(key, "test-run"));
        Assert.Equal(0, s.Get(shut, "refused"));
        Assert.Equal(["elsewhere", "refused"], Left().Order());

        (exit, said) = Undo(journal, true);   // the next try gets the one that was refused
        Assert.Equal(0, exit);
        Assert.Contains("  windows pieces: refused: put back", said);
        Assert.Equal(1, s.Get(shut, "refused"));
        Assert.Equal(["elsewhere"], Left());

        File.WriteAllText(journal, "{ cut off");
        (exit, said) = Undo(journal, true);
        Assert.Equal(1, exit);
        Assert.StartsWith("  windows pieces: the journal could not be read, so nothing was changed: ", Assert.Single(said));
        Assert.Equal("{ cut off", File.ReadAllText(journal));
    }
}

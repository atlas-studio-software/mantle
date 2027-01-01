using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mantle.Core.Data;

namespace Mantle.Core.Features.Usage;

/// <summary>
/// Where screen time and power use keep their history (lib/features/_usage-store.js): the folder usage/ under the data folder, the
/// same file names and JSON as the Electron Mantle, so his record carries on. Nothing is ever sent anywhere.
///   screentime.json          the whole record, written whole (tmp + rename). Exe file names only. Empty = deleted, not written.
///   power-YYYY-MM-DD.jsonl   one line per ~5 minutes, by the local date of its start; added at the end.
///                            App rows only in a line recorded while Screen time was on.
/// A damaged screentime.json is kept as screentime.json.bad and a fresh one started. A damaged power line is DELETED: it may name
/// apps, so no copy of it is kept. Both are said in <see cref="Notes"/>.
///
/// ONE THREAD: every call comes from the same thread (the feature's). There are no locks in here.
/// Every change to the disk goes through <see cref="SafeFile"/>, which asks the write gate first.
/// A method that can fail answers null for done, else plain words. Words and log lines carry a file's name and a reason, never a
/// path, an app, or an exception's own text. None throws.
/// </summary>
public sealed partial class UsageStore
{
    public const int PowerKeepDays = 3;
    const int MaxFile = 8 * 1024 * 1024;        // a file over this is not one of ours
    const string Screen = "screentime.json";
    const string StillNames = "Power history still names apps", OldCopies = "Power history: old copies could not be deleted",
        NotSaved = "Screen time could not be saved", NotPruned = "History past its days could not be deleted yet";

    [GeneratedRegex(@"^power-(\d{4}-\d{2}-\d{2})\.jsonl(\.bad|\.tmp)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PowerName();

    readonly string _dir;
    readonly SafeFile _files;
    readonly UsageDays _days;
    readonly Action<string> _log;
    readonly List<string> _notes = [];
    List<PowerBucket>? _cache;                  // the kept days' buckets, oldest first (loaded on first use)
    string? _blocked;                           // screentime.json could not be read OR moved aside: never write over it

    /// <param name="dir">The usage folder itself. Made on the first write, not before.</param>
    public UsageStore(string dir, SafeFile files, UsageDays days, Action<string>? log = null)
    {
        _dir = dir; _files = files; _days = days; _log = log ?? (_ => { });
    }

    /// <summary>What went wrong, for the replies: one line per problem, for this run. A later success takes its line away.</summary>
    public IReadOnlyList<string> Notes => _notes;

    string At(string name) => Path.Combine(_dir, name);
    void Note(string text) { if (_notes.Contains(text)) return; _notes.Add(text); _log(text); }
    void Unnote(string prefix) => _notes.RemoveAll(n => n.StartsWith(prefix, StringComparison.Ordinal));
    /// The one note of this kind there is now: an older, different one goes; the same one is not logged again.
    void Renote(string prefix, string? said) { _notes.RemoveAll(n => n != said && n.StartsWith(prefix, StringComparison.Ordinal)); if (said != null) Note(said); }
    static string Day(string name) => name.Substring(6, 10);
    static bool IsPower(string name) => name.StartsWith("power", StringComparison.OrdinalIgnoreCase);

    /// "the new copy could not be written (ENOSPC)" stands inside brackets here: the code alone.
    static string Bare(string no) => Written().Match(no) is { Success: true } m ? m.Groups[1].Value : no;
    [GeneratedRegex(@"^the new copy could not be written \((\w+)\)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Written();

    /// Delete one entry of the folder, a folder in a file's place too. Nothing there = done.
    string? Drop(string name) => Directory.Exists(At(name)) ? _files.RemoveFolder(At(name)) : File.Exists(At(name)) ? _files.Remove(At(name)) : null;

    string? Write(string name, byte[] bytes) => _files.WriteAtomic(At(name), bytes, At(name + ".tmp")) is { } no ? Bare(no) : null;

    /// Every name in the folder; none when there is no folder.
    (List<string> Names, string? Why) Names()
    {
        try { return (Directory.EnumerateFileSystemEntries(_dir).Select(p => Path.GetFileName(p)).ToList(), null); }
        catch (DirectoryNotFoundException) { return ([], null); }
        catch (Exception e) { return ([], SafeFile.Code(e)); }
    }

    /// The text; or Missing; or why not (TooBig: its size). Another program may be reading or writing the file meanwhile.
    (string? Text, bool Missing, string? Why, long TooBig) ReadText(string name)
    {
        try {
            using var fs = new FileStream(At(name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > MaxFile) return (null, false, null, fs.Length);
            using var r = new StreamReader(fs, Encoding.UTF8);
            return (r.ReadToEnd(), false, null, 0);
        } catch (Exception e) {
            string code = SafeFile.Code(e);
            return (null, code == "ENOENT", code, 0);
        }
    }

    // ---- screen time ------------------------------------------------------------------------------------------------------------

    /// <summary>The stored record; a fresh one when there is none or it cannot be used (kept as .bad, and a note says so).</summary>
    public ScreenTimeData LoadScreentime()
    {
        var (text, missing, why, tooBig) = ReadText(Screen);
        if (missing) return new();
        if (text == null)
            return Fresh(tooBig > 0 ? "is " + (tooBig / 1048576d).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB, far more than screen time ever needs"
                : "could not be read (" + why + ")", "could not be read or moved aside");
        ScreenTimeData? data = null;
        bool mended = false;
        string? problem;
        try {
            using var doc = JsonDocument.Parse(text);
            (data, mended, problem) = ScreenTimeData.Parse(doc.RootElement);
            if (data == null) problem = "is not usable (" + UsageWords.Scrub(problem) + ")";   // it may quote a word of the file
        } catch (Exception) { problem = "is damaged (not valid JSON)"; }
        if (data == null) return Fresh(problem!, "could not be moved aside");
        // a path or a title dropped on the way in: it leaves the disk now, not at the next save
        if (mended && Write(Screen, data.ToJson()) is { } no)
            Note("Screen time history could not be rewritten without program paths (" + no + "); it is tried again at the next save");
        return data;
    }

    ScreenTimeData Fresh(string problem, string blocked)
    {
        string? no = _files.MoveAside(At(Screen), At(Screen + ".bad"), over: true);
        if (no != null) _blocked = Screen + " " + blocked + ", so nothing is written over it this run";
        Note("Screen time history started fresh: " + Screen + " " + problem + "; " + (no == null ? "it was kept as " + Screen + ".bad" : "it could not be moved aside (" + no + ")"));
        return new();
    }

    /// <summary>Save the record. An empty one deletes the file. Null, or why not (a note too, until a save succeeds).</summary>
    public string? SaveScreentime(ScreenTimeData data)
    {
        if (_blocked != null) { string why = "Screen time is not saved: " + _blocked; Note(why); return why; }
        string? no = data.IsEmpty ? Drop(Screen) ?? Drop(Screen + ".tmp") : Write(Screen, data.ToJson());
        if (no == null) {
            Unnote(NotSaved);
            Unnote("Screen time history could not be rewritten");
            return null;
        }
        string said = NotSaved + " (" + no + "); it keeps counting and tries again in 5 minutes";
        Note(said);
        return said;
    }

    /// <summary>Clear history: screentime.json and every screentime* copy are deleted, never moved aside. Null, or what is still there.</summary>
    public string? ClearScreentime()
    {
        var (names, why) = Names();
        string? said = null;
        if (why != null) said = "Screen time history could not be cleared: its folder could not be read (" + why + ")";
        else if (DropAll(names.Where(n => n.StartsWith("screentime", StringComparison.OrdinalIgnoreCase))) is { Count: > 0 } left)
            said = "Screen time history was not fully deleted: " + string.Join(", ", left) + " could not be removed; try Clear history again";
        if (said != null) { _log(said); return said; }
        _blocked = null;                        // the file that could not be read is gone with the rest
        Unnote("Screen time");
        return null;
    }

    /// Every one is tried; what is left, each with its reason.
    List<string> DropAll(IEnumerable<string> names)
    {
        var left = new List<string>();
        foreach (string n in names) if (Drop(n) is { } no) left.Add(n + " (" + no + ")");
        return left;
    }

    // ---- power use --------------------------------------------------------------------------------------------------------------

    /// One power file's buckets. Left = why the file on disk may still name apps (not read, or not written back). Damaged lines
    /// go; a line from before the per-app rule loses its app rows; a path used as a key becomes the exe name.
    (List<PowerBucket> List, string? Left) ReadPower(string name)
    {
        string about = "Power history for " + Day(name);
        var (text, missing, why, tooBig) = ReadText(name);
        if (tooBig > 0) {
            string? no = Drop(name);
            Note(about + " was not used: " + name + " is too big; " + (no == null ? "it was deleted" : "it could not be deleted (" + no + ")"));
            return ([], no);
        }
        string notBe = about + " could not be";
        if (text == null && !missing) { Renote(notBe, notBe + " read (" + why + ")"); return ([], why); }
        var good = new List<PowerBucket>();
        int bad = 0;
        bool mended = false;
        foreach (string line in (text ?? "").Split('\n')) {
            if (string.IsNullOrWhiteSpace(line)) continue;
            PowerBucket? b = null;
            try {
                using var doc = JsonDocument.Parse(line);
                (b, bool m) = PowerBucket.Parse(doc.RootElement);
                mended |= b != null && m;
            } catch (Exception) { b = null; }
            if (b != null) good.Add(b); else bad++;
        }
        string? left = bad > 0 || mended ? Rewrite(name, good) : null;
        string lines = bad + (bad == 1 ? " damaged line" : " damaged lines");
        Renote(notBe, left == null ? null
            : notBe + (bad > 0 ? " cleaned: " + lines + " could not be deleted (" : " rewritten without app names (") + left + "); it is tried again at the next start");
        if (bad > 0 && left == null) Note(about + ": " + lines + (bad == 1 ? " was" : " were") + " deleted");
        return (good, left);
    }

    /// Write a power file back from its buckets; none = delete it.
    string? Rewrite(string name, IReadOnlyList<PowerBucket> list)
        => list.Count == 0 ? Drop(name) : Write(name, Encoding.UTF8.GetBytes(string.Concat(list.Select(b => b.ToJson() + "\n"))));

    /// <summary>Screen time off: every kept power file keeps its totals only, every copy (.tmp, .bad, any other power* entry) is
    /// deleted, and so are the app rows in memory. Null = no app is named any more; else the files that may still name one, a file
    /// that could not be read or written back included: call it again at the next change and every 24 hours.</summary>
    public string? StripPower()
    {
        if (_cache != null) _cache = _cache.Select(b => b.WithoutApps()).ToList();
        var (names, why) = Names();
        string? said = null;
        if (why != null) said = StillNames + ": its folder could not be read (" + why + ")";
        else {
            var left = new List<string>();
            foreach (string n in names.Where(IsPower)) {
                string? no;
                if (PowerName().Match(n) is not { Success: true } m || m.Groups[2].Success || Directory.Exists(At(n))) no = Drop(n);
                else {
                    (var list, no) = ReadPower(n);
                    if (list.Any(b => b.PerApp)) no = Rewrite(n, list.Select(b => b.WithoutApps()).ToList());   // the whole file again: its answer counts
                    if (no == null) Unnote("Power history for " + Day(n) + " could not be");
                }
                if (no != null) left.Add(n + " (" + no + ")");
            }
            if (left.Count > 0) said = StillNames + ": " + string.Join(", ", left) + "; it is tried again at the next change and every 24 hours";
        }
        Renote(StillNames, said);
        return said;
    }

    /// <summary>At start, while power use is on: deletes the .tmp and .bad copies an older run left and reads every kept day once, so
    /// that a file from before the per-app rule loses its app rows now. Null, or everything that could not be done.</summary>
    public string? Migrate(long now)
    {
        var (names, why) = Names();
        var left = why != null ? [why] : DropAll(names.Where(n => IsPower(n)
            && (n.EndsWith(".bad", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))));
        string? said = left.Count > 0 ? OldCopies + " (" + string.Join(", ", left) + ")" : null;
        Renote(OldCopies, said);
        (_cache, var days) = Load(now);
        string? read = days.Count > 0 ? "Power history could not be read or rewritten: " + string.Join(", ", days) : null;   // each has its own note
        return said != null && read != null ? said + "; " + read : said ?? read;
    }

    (List<PowerBucket> List, List<string> Left) Load(long now)
    {
        var all = new List<PowerBucket>();
        var left = new List<string>();
        for (int i = PowerKeepDays - 1; i >= 0; i--) {
            string name = "power-" + _days.DateBefore(now, i) + ".jsonl";
            var (list, no) = ReadPower(name);
            all.AddRange(list);
            if (no != null) left.Add(name + " (" + no + ")");
        }
        return (all.OrderBy(b => b.T).ToList(), left);
    }

    /// <summary>The stored buckets of the last 3 local days, oldest first. From memory after the first call.</summary>
    public IReadOnlyList<PowerBucket> Buckets(long now) => _cache ??= Load(now).List;

    /// <summary>Add one bucket, in memory and on disk. Null, or why the disk has it not.</summary>
    public string? AppendBucket(PowerBucket b, long now)
    {
        (_cache ??= Load(now).List).Add(b);
        string? no = _files.AppendText(At("power-" + _days.DateKey((long)b.T) + ".jsonl"), b.ToJson() + "\n");
        if (no == null) return null;
        string why = "Power history could not be saved (" + no + "); this session's readings are kept in memory only";
        Note(why);
        return why;
    }

    /// <summary>Clear power history, and power use switched off: every power* entry is deleted at once, never moved aside, and the
    /// buckets in memory go. Null, or what is still there.</summary>
    public string? ClearPower()
    {
        _cache = [];
        var (names, why) = Names();
        string? said = null;
        if (why != null) said = "Power history could not be cleared: its folder could not be read (" + why + ")";
        else if (DropAll(names.Where(IsPower)) is { Count: > 0 } left)
            said = "Power history was not fully deleted: " + string.Join(", ", left) + " could not be removed; try again";
        if (said != null) { Note(said); return said; }
        Unnote("Power history");                // every one of them was about a file that is gone
        return null;
    }

    /// <summary>Is any power file or copy on disk? Yes when the folder cannot be read.</summary>
    public bool HasPower() { var (names, why) = Names(); return why != null || names.Any(IsPower); }

    /// <summary>Delete what is past its days: power files and copies older than 3 local days, a kept damaged screen-time copy last
    /// written more than 30 days ago, and the old buckets in memory. The days inside screentime.json are ScreenTime.Prune's. Call it at
    /// start, every 24 hours and before each save. How many went; one that could not go is in the notes until it does.</summary>
    public int Prune(long now)
    {
        string from = _days.DateBefore(now, PowerKeepDays - 1);
        var left = new List<string>();
        int gone = 0;
        var (names, why) = Names();
        if (why != null) left.Add("its folder could not be read (" + why + ")");
        foreach (string n in names) {
            bool old = PowerName().Match(n) is { Success: true } m && string.CompareOrdinal(m.Groups[1].Value, from) < 0;
            if (!old && n.StartsWith("screentime", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".bad", StringComparison.OrdinalIgnoreCase)) {
                try { old = new DateTimeOffset(File.GetLastWriteTimeUtc(At(n))).ToUnixTimeMilliseconds() < now - ScreenTime.KeepDays * 86_400_000L; }
                catch (Exception e) { left.Add(n + " (" + SafeFile.Code(e) + ")"); }
            }
            if (!old) continue;
            if (Drop(n) is { } no) left.Add(n + " (" + no + ")"); else gone++;
        }
        Renote(NotPruned, left.Count > 0 ? NotPruned + ": " + string.Join(", ", left) + "; it is tried again every 24 hours" : null);
        if (_cache != null) {
            long start = _days.Ms(_days.Wall(now).Date.AddDays(-(PowerKeepDays - 1)));
            _cache.RemoveAll(b => b.End <= start);
        }
        return gone;
    }

    /// <summary>Forget the buckets in memory: a file changed under us (tests).</summary>
    public void Reset() => _cache = null;
}

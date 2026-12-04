using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// Lane shadow-exit-gate (EM t_815fa7), after UiTimerExitTests: CI run GH 47334356940 crashed on exit (stowed 0x8001010E)
/// when LauncherSurface LvShadow's posted lambda made a WriteableBitmap after the app loop was asked to end. WinUI drains
/// the UI queue after Application.Exit, so work a background task posts to the UI thread can run after App.LeaveLoop
/// closed the exit gate (Mantle.Core.Lifecycle.UiExitGate.App) and touch XAML that is going away. Read as source (no WinUI
/// in this project), over every .cs in Mantle.App:
///  (a) a raw .TryEnqueue( inside a Task.Run( or a .ContinueWith( body starts its lambda with the gate
///      (if (UiExitGate.App.Closed ...) return; or if (!UiExitGate.App.Pass(...) ...) return;); PostUi asks the gate
///      itself, so it is never flagged;
///  (b) after an awaited Task.Run (the method resumes on the UI thread) the gate is asked before any XAML is made.
/// Heuristics, kept simple on purpose: comments and the inside of string and char literals are blanked first (indexes and
/// lines kept), then "inside a Task.Run / ContinueWith body" means between that call's balanced parens; a TryEnqueue's
/// lambda is the first "=>" inside its own parens, and only a block body whose first statement is the gate passes (a
/// method group or an expression body is flagged). For (b): from the end of the awaited statement (or, when the await sits
/// in a try block, from the end of that try's catch / finally blocks), at most 600 chars of the same block are read; when
/// they make XAML (new WriteableBitmap(, new Image, .Source =) the gate must come first. A call to a method of the same
/// file whose body makes XAML counts too (one level: that method's own helpers are not followed; a method is a name after
/// a type, its (...) and a { block); XAML made through another file's method is not seen.
public class UiPostExitTests
{
    static string NativeDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));
    static string AppDir => Path.Combine(NativeDir(), "src", "Mantle.App");

    static IEnumerable<(string File, string Code)> Sources() => Directory.EnumerateFiles(AppDir, "*.cs", SearchOption.AllDirectories)
        .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
        .OrderBy(f => f, StringComparer.Ordinal)
        .Select(f => (Path.GetRelativePath(AppDir, f).Replace('\\', '/'), File.ReadAllText(f)));

    static readonly Regex Run = new(@"\bTask\.Run\(");
    static readonly Regex Cont = new(@"\.ContinueWith\(");
    static readonly Regex Enq = new(@"\.TryEnqueue\(");
    static readonly Regex AwaitRun = new(@"\bawait\s+(?:System\.Threading\.Tasks\.)?Task\.Run\(");
    static readonly Regex IfOpen = new(@"\G\{\s*if\s*\(");
    static readonly Regex ReturnSemi = new(@"\G\s*return\s*;");
    static readonly Regex GateClosed = new(@"^(?:Mantle\.Core\.Lifecycle\.)?UiExitGate\.App\.Closed\s*(?:$|\|\|)");
    static readonly Regex GatePass = new(@"^!\s*(?:Mantle\.Core\.Lifecycle\.)?UiExitGate\.App\.Pass\([^()]*\)\s*(?:$|\|\|)");
    static readonly Regex GateAny = new(@"UiExitGate\.App\.(?:Closed|Pass\()");
    static readonly Regex Xaml = new(@"\bnew\s+(?:WriteableBitmap\s*\(|Image\b)|\.Source\s*=(?!=)");
    static readonly Regex CatchOrFinally = new(@"\G\s*(?:catch\b\s*(?:\([^()]*\))?\s*(?:when\s*\((?:[^()]|\([^()]*\))*\))?|finally\b)\s*\{");
    static readonly Regex Decl = new(@"\b[\w<>\[\]?.,\s]+?\s(?<name>[A-Za-z_]\w*)\s*\([^;{}()]*(?:\([^;{}()]*\)[^;{}()]*)*\)\s*\{");
    static readonly HashSet<string> NotMethods = new(StringComparer.Ordinal)
    {
        "if", "for", "foreach", "while", "switch", "catch", "using", "lock", "fixed", "when", "base", "this", "return", "new",
        "nameof", "typeof", "sizeof", "default", "checked", "unchecked",
    };

    /// The code with every comment and the inside of every string and char literal turned to spaces (newlines kept), so
    /// indexes and line numbers stay and a paren or a brace in a string or a comment counts for nothing.
    public static string Blank(string code)
    {
        var o = code.ToCharArray();
        void Wipe(int a, int b) { for (int x = a; x < b && x < o.Length; x++) if (o[x] != '\n' && o[x] != '\r') o[x] = ' '; }
        int i = 0, n = code.Length;
        while (i < n)
        {
            char c = code[i];
            if (c == '/' && i + 1 < n && code[i + 1] == '/') { int e = code.IndexOf('\n', i); if (e < 0) e = n; Wipe(i, e); i = e; continue; }
            if (c == '/' && i + 1 < n && code[i + 1] == '*') { int e = code.IndexOf("*/", i + 2, StringComparison.Ordinal); e = e < 0 ? n : e + 2; Wipe(i, e); i = e; continue; }
            if (StringStart(code, i) is { } s) { int e = StringEnd(code, s.Quote, s.Interp, s.Verbatim); Wipe(s.Quote + 1, e); i = e + 1; continue; }
            if (c == '\'') { int e = CharEnd(code, i); Wipe(i + 1, e); i = e + 1; continue; }
            i++;
        }
        return new string(o);
    }

    /// A string literal starting at i ($, @ or both, then the quote): where its opening quote is and what kind it is.
    static (int Quote, bool Interp, bool Verbatim)? StringStart(string code, int i)
    {
        int j = i;
        while (j < code.Length && j - i < 3 && (code[j] == '$' || code[j] == '@')) j++;
        if (j >= code.Length || code[j] != '"') return null;
        string pre = code.Substring(i, j - i);
        return (j, pre.Contains('$'), pre.Contains('@'));
    }

    /// The index of a string literal's closing quote (raw """ strings, verbatim "" escapes, interpolation holes with
    /// strings of their own).
    static int StringEnd(string code, int q, bool interp, bool verbatim)
    {
        if (string.CompareOrdinal(code, q, "\"\"\"", 0, 3) == 0)
        {
            int n = 0;
            while (code[q + n] == '"') n++;
            return code.IndexOf(new string('"', n), q + n, StringComparison.Ordinal) + n - 1;
        }
        int k = q + 1;
        while (true)
        {
            char c = code[k];
            if (!verbatim && c == '\\') { k += 2; continue; }
            if (c == '"')
            {
                if (verbatim && k + 1 < code.Length && code[k + 1] == '"') { k += 2; continue; }
                return k;
            }
            if (interp && c == '{')
            {
                if (code[k + 1] == '{') { k += 2; continue; }
                k = HoleEnd(code, k + 1);
                continue;
            }
            k++;
        }
    }

    /// Just past the } that closes an interpolation hole opened before k.
    static int HoleEnd(string code, int k)
    {
        int depth = 1;
        while (true)
        {
            if (StringStart(code, k) is { } s) { k = StringEnd(code, s.Quote, s.Interp, s.Verbatim) + 1; continue; }
            char c = code[k];
            if (c == '\'') { k = CharEnd(code, k) + 1; continue; }
            if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return k + 1;
            k++;
        }
    }

    /// The index of a char literal's closing quote ('x', '\n', 'A').
    static int CharEnd(string code, int i) => code[i + 1] == '\\' ? code.IndexOf('\'', i + 2) : i + 2;

    /// The ( or { at open's matching close, in blanked code.
    static int CloseOf(string code, int open)
    {
        char o = code[open], c = o == '(' ? ')' : '}';
        int d = 0;
        for (int k = open; k < code.Length; k++)
        {
            if (code[k] == o) d++;
            else if (code[k] == c && --d == 0) return k;
        }
        return code.Length - 1;
    }

    static int Line(string code, int at)
    {
        int line = 1;
        for (int k = 0; k < at; k++) if (code[k] == '\n') line++;
        return line;
    }

    /// The block at brace starts with the gate: if (UiExitGate.App.Closed [|| ...]) return; or
    /// if (!UiExitGate.App.Pass(...) [|| ...]) return; (with or without Mantle.Core.Lifecycle.).
    static bool GatedFirst(string code, int brace)
    {
        var m = IfOpen.Match(code, brace);
        if (!m.Success) return false;
        int po = m.Index + m.Length - 1, pc = CloseOf(code, po);
        string cond = code.Substring(po + 1, pc - po - 1).Trim();
        return (GateClosed.IsMatch(cond) || GatePass.IsMatch(cond)) && ReturnSemi.IsMatch(code, pc + 1);
    }

    /// The word "try" (whole) is the last thing before k, spaces aside.
    static bool TryBefore(string code, int k)
    {
        int e = k - 1;
        while (e >= 0 && char.IsWhiteSpace(code[e])) e--;
        if (e < 2 || code[e - 2] != 't' || code[e - 1] != 'r' || code[e] != 'y') return false;
        return e < 3 || !(char.IsLetterOrDigit(code[e - 3]) || code[e - 3] == '_');
    }

    /// The methods (constructors and local functions too) declared in this blanked file whose { block makes XAML, as a
    /// regex for a call to any of them (null when none), and where every declared name sits (a declaration is no call).
    static (Regex? Call, HashSet<int> DeclAt) Makers(string code)
    {
        var names = new List<string>();
        var declAt = new HashSet<int>();
        foreach (Match dm in Decl.Matches(code))
        {
            var nm = dm.Groups["name"];
            if (NotMethods.Contains(nm.Value)) continue;
            declAt.Add(nm.Index);
            int bo = dm.Index + dm.Length - 1;
            if (!names.Contains(nm.Value) && Xaml.IsMatch(code.Substring(bo, CloseOf(code, bo) - bo + 1))) names.Add(nm.Value);
        }
        var call = names.Count == 0 ? null : new Regex(@"\b(?:" + string.Join("|", names.Select(n => Regex.Escape(n))) + @")\s*\(");
        return (call, declAt);
    }

    /// The first place in code[start, stop) that makes XAML, itself or through a call to one of this file's makers; -1 if
    /// none.
    static int XamlAt(string code, int start, int stop, Regex? call, HashSet<int> declAt)
    {
        string window = code.Substring(start, stop - start);
        var x = Xaml.Match(window);
        int at = x.Success ? start + x.Index : -1;
        if (call != null)
            for (var c = call.Match(window); c.Success; c = c.NextMatch())
            {
                int ci = start + c.Index;
                if (declAt.Contains(ci)) continue;
                if (at < 0 || ci < at) at = ci;
                break;
            }
        return at;
    }

    /// Every post from a background task that can reach the UI thread after the exit began: "file:line kind".
    public static List<string> Offenders(IEnumerable<(string File, string Code)> sources)
    {
        var bad = new List<string>();
        foreach (var (file, raw) in sources)
        {
            string code = Blank(raw);

            // (a) a raw TryEnqueue inside a Task.Run or ContinueWith body; the innermost such body names the kind
            var spans = new List<(int Open, int Close, string Kind)>();
            foreach (Match m in Run.Matches(code)) { int o = m.Index + m.Length - 1; spans.Add((o, CloseOf(code, o), "TryEnqueue after Task.Run")); }
            foreach (Match m in Cont.Matches(code)) { int o = m.Index + m.Length - 1; spans.Add((o, CloseOf(code, o), "TryEnqueue in ContinueWith")); }
            foreach (Match m in Enq.Matches(code))
            {
                int at = m.Index;
                (int Open, int Close, string Kind)? inner = null;
                foreach (var s in spans)
                    if (s.Open < at && at < s.Close && (inner == null || s.Open > inner.Value.Open)) inner = s;
                if (inner == null) continue;
                int po = m.Index + m.Length - 1, pc = CloseOf(code, po);
                int a = code.IndexOf("=>", po + 1, pc - po - 1, StringComparison.Ordinal);
                bool ok = false;
                if (a >= 0)
                {
                    int b = a + 2;
                    while (char.IsWhiteSpace(code[b])) b++;
                    ok = code[b] == '{' && GatedFirst(code, b);
                }
                if (!ok) bad.Add($"{file}:{Line(code, at)} {inner.Value.Kind}");
            }

            // (b) an awaited Task.Run resumes on the UI thread: the gate before any XAML in the rest of that block (made
            // there, or by a call to a method of this file that makes it)
            var awaits = AwaitRun.Matches(code);
            if (awaits.Count == 0) continue;
            var (call, declAt) = Makers(code);
            foreach (Match m in awaits)
            {
                int po = m.Index + m.Length - 1, pc = CloseOf(code, po);
                int end = code.IndexOf(';', pc) + 1;
                int d = 0, k = m.Index - 1;
                for (; k >= 0; k--)
                {
                    if (code[k] == '}') d++;
                    else if (code[k] == '{') { if (d == 0) break; d--; }
                }
                if (k >= 0 && TryBefore(code, k))
                {
                    end = CloseOf(code, k) + 1;
                    for (var t = CatchOrFinally.Match(code, end); t.Success; t = CatchOrFinally.Match(code, end))
                        end = CloseOf(code, t.Index + t.Length - 1) + 1;
                }
                int stop = Math.Min(code.Length, end + 600), w = end;
                d = 0;
                for (; w < stop; w++)
                {
                    if (code[w] == '{') d++;
                    else if (code[w] == '}' && --d < 0) break;
                }
                int xi = XamlAt(code, end, w, call, declAt);
                if (xi < 0) continue;
                var g = GateAny.Match(code.Substring(end, w - end));
                if (g.Success && end + g.Index < xi) continue;
                bad.Add($"{file}:{Line(code, m.Index)} after await Task.Run");
            }
        }
        return bad;
    }

    [Fact]
    public void Every_post_from_a_background_task_to_the_UI_thread_is_dropped_once_the_exit_began()
    {
        var sources = Sources().ToList();
        Assert.True(sources.Count >= 100, $"only {sources.Count} .cs files found under Mantle.App: this check lost its way");
        var bad = Offenders(sources);
        Assert.True(bad.Count == 0, $"{bad.Count} posts from a background task reach the UI thread without the exit gate first (\"{UiTimerExitTests.Gate}\", or PostUi):\n" + string.Join("\n", bad));
    }

    [Fact]
    public void The_background_post_check_flags_an_ungated_post_and_passes_a_gated_one()
    {
        var samples = new (string File, string Code)[]
        {
            ("gated.cs", """
                class A
                {
                    void Shadow(DispatcherQueue q)
                    {
                        _ = Task.Run(() =>
                        {
                            var px = Blur("a shadow (light");
                            q.TryEnqueue(() => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; _img.Source = Bitmap(px); });
                        });
                    }
                }
                """),
            ("gated-pass.cs", """
                class B
                {
                    void Shadow(DispatcherQueue q, string key)
                    {
                        Task.Run(() => Blur()).ContinueWith(t => q.TryEnqueue(() =>
                        {
                            if (!UiExitGate.App.Pass("a shadow (late)") || key != _key) return;
                            _host.Children.Add(new Image { Source = Bitmap(t.Result) });
                        }), TaskScheduler.Default);
                    }
                }
                """),
            ("ungated.cs", """
                class C
                {
                    void Shadow(DispatcherQueue dq, string key)
                    {
                        _ = System.Threading.Tasks.Task.Run(() =>
                        {
                            var px = Blur();
                            dq?.TryEnqueue(() =>
                            {
                                if (key != _key) return;
                                _shadow.Source = Bitmap(px);
                            });
                        });
                    }
                }
                """),
            ("continue.cs", """
                class D
                {
                    void Stats(DispatcherQueue q) => _ = Task.Run(() => Read()).ContinueWith(t => q.TryEnqueue(() => _panes.SetStats(t.Result)), TaskScheduler.Default);
                }
                """),
            ("postui.cs", """
                class E
                {
                    void Shadow(DispatcherQueue q)
                    {
                        // Task.Run(() => q.TryEnqueue(() => _img.Source = null)); in a comment counts for nothing
                        Log("Task.Run(() => q.TryEnqueue(");
                        _ = Task.Run(() =>
                        {
                            var px = Blur();
                            q.PostUi("a shadow", () => _img.Source = Bitmap(px));
                        });
                        q.TryEnqueue(() => _img.Source = null);
                    }
                }
                """),
            ("await-ungated.cs", """
                class F
                {
                    static async Task<WriteableBitmap?> Make(string path, int w, int h)
                    {
                        byte[] px;
                        try { px = await Task.Run(() => Decode(path, w, h)); }
                        catch (Exception e) { Log("the still could not be decoded (" + e.Message + ")"); return null; }
                        var bmp = new WriteableBitmap(w, h);
                        px.CopyTo(bmp.PixelBuffer);
                        return bmp;
                    }
                }
                """),
            ("await-gated.cs", """
                class G
                {
                    static async Task<WriteableBitmap?> Make(string path, int w, int h)
                    {
                        byte[] px;
                        try { px = await Task.Run(() => Decode(path, w, h)); }
                        catch (Exception e) { Log($"the still could not be decoded ({e.Message})"); return null; }
                        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return null;
                        var bmp = new WriteableBitmap(w, h);
                        px.CopyTo(bmp.PixelBuffer);
                        return bmp;
                    }
                }
                """),
            ("await-plain.cs", """
                class H
                {
                    async Task Gc()
                    {
                        await Task.Run(() => GC.Collect()).ConfigureAwait(true);
                        Log("a full GC ran");
                    }
                }
                """),
            ("await-helper.cs", """
                class I
                {
                    static async Task<WriteableBitmap?> Make(string path, int w, int h)
                    {
                        byte[] px;
                        try { px = await Task.Run(() => Decode(path, w, h)); }
                        catch (Exception e) { Log("the still could not be decoded (" + e.Message + ")"); return null; }
                        return Bitmap(px, w, h);
                    }
                    static WriteableBitmap Bitmap(byte[] px, int w, int h)
                    {
                        var b = new WriteableBitmap(w, h);
                        px.CopyTo(b.PixelBuffer);
                        return b;
                    }
                }
                """),
            ("await-helper-gated.cs", """
                class J
                {
                    static async Task<WriteableBitmap?> Make(string path, int w, int h)
                    {
                        byte[] px;
                        try { px = await Task.Run(() => Decode(path, w, h)); }
                        catch (Exception e) { Log("the still could not be decoded (" + e.Message + ")"); return null; }
                        if (UiExitGate.App.Closed) return null;
                        return Bitmap(px, w, h);
                    }
                    static WriteableBitmap Bitmap(byte[] px, int w, int h)
                    {
                        var b = new WriteableBitmap(w, h);
                        px.CopyTo(b.PixelBuffer);
                        return b;
                    }
                }
                """),
        };
        var bad = Offenders(samples);
        Assert.Equal(string.Join("\n", new[] {
            "ungated.cs:8 TryEnqueue after Task.Run",
            "continue.cs:3 TryEnqueue in ContinueWith",
            "await-ungated.cs:6 after await Task.Run",
            "await-helper.cs:6 after await Task.Run",
        }), string.Join("\n", bad));
    }
}

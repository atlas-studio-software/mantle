using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Look;

/// <summary>
/// The R3 windows' theme rule (r3-all fix, the Engineering Manager's t_c24578 on the CEO's word t_bf1e84), pinned on the
/// source: run 46519094348 lost Mantle's task manager at its first open with COMException 0x800F0902, because its theme
/// pass wrote a Button's Resources keys on a window that already had its content. Now a theme pass (the task manager's
/// ListTheme, Settings' ApplyTheme, the notes pad's PadTheme) writes NO Resources key: it repaints the surface's own
/// brushes in place (OwnedInk.Theme), and the painters that re-wrote keys on every theme change are gone. The live
/// behaviour is UiTests' ThemeFlipTests (all three open, dark -> light -> dark, alive and repainted).
/// </summary>
public class ThemeInPlaceTests
{
    static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    static string AppDir => Path.GetFullPath(Path.Combine(Here(), "..", "..", "..", "src", "Mantle.App"));
    static string Src(params string[] rel) => File.ReadAllText(Path.Combine(new[] { AppDir }.Concat(rel).ToArray()));

    /// A resource key WRITTEN (an assignment, not a read or a TryGetValue).
    static readonly Regex ResourceWrite = new(@"\.Resources\[[^\]]*\]\s*=(?!=)");

    /// The body of the method <paramref name="name"/> (its first declaration with a block body), braces balanced.
    static string Body(string code, string name)
    {
        var m = Regex.Match(code, @"\bvoid\s+" + Regex.Escape(name) + @"\s*\([^)]*\)\s*\{");
        Assert.True(m.Success, "no method " + name);
        int depth = 1, i = m.Index + m.Length;
        for (; i < code.Length && depth > 0; i++) { if (code[i] == '{') depth++; else if (code[i] == '}') depth--; }
        return code.Substring(m.Index, i - m.Index);
    }

    [Theory]
    [InlineData("Surfaces/TaskManagerWindow/TaskMgrSurface.Shell.cs", "ShellTheme")]
    [InlineData("Surfaces/Settings/SettingsSurface.cs", "ApplyTheme")]
    [InlineData("Surfaces/QuickNotes/NotesSurface.Pad.cs", "PadTheme")]
    public void A_theme_pass_writes_no_resource_key_and_repaints_its_own_brushes_in_place(string file, string method)
    {
        string body = Body(Src(file.Split('/')), method);
        var writes = ResourceWrite.Matches(body).Select(x => x.Value).ToArray();
        Assert.True(writes.Length == 0, $"{file} {method} writes Resources keys: {string.Join(", ", writes)}");
        Assert.Matches(@"_(ink|ui)\.Theme\(_dark\)", body);                    // the task manager's parts (TaskUi) hold its ink
    }

    [Theory]
    [InlineData("Surfaces/TaskManagerWindow/TaskMgrSurface.Shell.cs", @"\bvoid\s+Paint\s*\(\s*Button\b")]
    [InlineData("Surfaces/Settings/SettingsSurface.cs", @"\bPaintButton\s*\(")]
    [InlineData("Surfaces/QuickNotes/NotesSurface.Pad.cs", @"\bPaint(?:Round|Pill)\s*\(")]
    public void The_painters_that_re_wrote_keys_on_every_theme_change_are_gone(string file, string pattern)
    {
        Assert.DoesNotMatch(new Regex(pattern), Src(file.Split('/')));
    }

    /// LOOK-021, 029: the app has its theme before its first window; the look is made, told, and only then follows look.json.
    [Fact]
    public void The_theme_is_there_before_the_first_window_and_before_the_shared_look_is_read()
    {
        string app = Src("App.xaml.cs");
        int At(string text) { int i = app.IndexOf(text, StringComparison.Ordinal); Assert.True(i >= 0, text); return i; }
        int[] order = { At("RequestedTheme = "), At("_window = new BarWindow()"), At("_look = new LookShell("), At("ThemeNow = _look.Payload();"), At("_look.Start();"), At("_events.Replay(\"theme\"") };
        Assert.Equal(order.OrderBy(i => i), order);
    }

    [Fact]
    public void OwnedInk_never_dresses_a_button_already_in_its_window_and_repaints_by_Color()
    {
        string code = Src("Shell", "Levitate", "OwnedInk.cs");
        string dress = Body(code.Replace("public bool Dress(", "void Dress("), "Dress");
        Assert.Contains("if (b.XamlRoot != null)", dress);
        string theme = Body(code, "Theme");
        Assert.Contains("b.Color = ", theme);
        Assert.DoesNotMatch(ResourceWrite, theme);
    }

    [Fact]
    public void A_task_manager_window_that_failed_while_it_was_made_is_let_go()
    {
        string code = Src("Surfaces", "TaskManagerWindow", "TaskMgrSurface.cs");
        Assert.Contains("if (step != \"again\") LetGo(\"it failed at \" + step);", code);
        string letGo = Body(code, "LetGo");
        Assert.Contains("_win = null;", letGo);
        Assert.Contains("_hwnd = IntPtr.Zero;", letGo);
    }
}

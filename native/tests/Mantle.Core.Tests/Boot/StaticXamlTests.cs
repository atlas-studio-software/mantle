using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Boot;

/// <summary>
/// lane n-startfix: no static of Mantle.App makes a XAML object when its class is first touched. A static field's value is
/// made on whichever thread touches the class first; on the host thread that throws 0x8001010E, and a settings class touched
/// there once took the whole start job down (no surfaces, no quick settings, no sidecar). The safe form is made on use, on
/// the UI thread: <c>static FontFamily? _icons; static FontFamily Icons => _icons ??= new("...");</c>.
/// Read as source: fields and auto-properties with a value, static constructors, and values that come from a static method
/// or property which makes one. Bodies of lambdas run later, so they do not count.
/// </summary>
public class StaticXamlTests
{
    const string Xaml = @"(?:FontFamily|[A-Z]\w*Brush|Brush|GradientStop(?:Collection)?|[A-Z]\w*Geometry|Geometry|Style|Setter|Storyboard"
        + @"|[A-Z]\w*(?:Animation|KeyFrame|KeyFrames|Ease|Transform|Transition|TransitionCollection|Source|Bitmap|Icon|Panel|Presenter|Button|Flyout|Template)"
        + @"|KeySpline|Transform|TransformGroup|Grid|Border|Canvas|TextBlock|TextBox|RichTextBlock|Viewbox|Image|Rectangle|Ellipse|ScrollViewer|ToggleSwitch|Slider"
        + @"|ContentControl|UserControl|Window|UIElement|FrameworkElement|DependencyObject|DependencyProperty|ResourceDictionary|ThemeShadow|DispatcherTimer|DispatcherQueue(?:Timer)?)";

    static readonly Regex Decl = new(@"\bstatic\s+(?:(?:readonly|unsafe|volatile|new)\s+)*(?<type>[\w.:]+(?:<[^=;(){}]*>)?\??\*?(?:\[[\],]*\]\??)*|\([^=;{}]*?\)(?:\[\])*\??)\s+(?<name>\w+)(?:\s*,\s*\w+)*\s*(?:\{\s*get;[^{}]*\}\s*)?=(?![=>])");
    static readonly Regex Maker = new(@"\bstatic\s+(?:(?:readonly|unsafe|new|partial)\s+)*(?<type>[\w.:]+(?:<[^=;(){}]*>)?\??(?:\[\]\??)*)\s+(?<name>\w+)\s*(?:<\w+>\s*)?(?:\([^;{}]*?\)\s*(?:where[^{]*)?(?:=>|\{)|=>|\{)");
    static readonly Regex Ctor = new(@"\bstatic\s+(?<name>\w+)\s*\(\s*\)\s*(?:=>|\{)");
    static readonly Regex Class = new(@"\b(?:class|struct|record|interface)\s+(\w+)");
    static readonly Regex Makes = new(@"\bnew\s+(?:[\w.:]+\.)?(?:" + Xaml + @"|Path)\s*(?:\(|\{)|\bXamlReader\.Load|\bDependencyProperty\.Register|\bGetForCurrentThread\(|\bApplication\.Current\b");
    static readonly Regex OfXaml = new(@"(?<!\w)" + Xaml + @"(?!\w)");
    static readonly Regex Skipped = new(@"//[^\r\n]*|/\*[\s\S]*?\*/|""""""[\s\S]*?""""""|\$?@""(?:[^""]|"""")*""|\$?""(?:\\.|[^""\\\r\n])*""|'(?:\\.|[^'\\\r\n])+'");
    static readonly Regex Bag = new(@"^(?:[\w.]+\.)?\w+<[\s\S]*>\??$"), Late = new(@"^(?:[\w.]+\.)?Lazy<"), Nothing = new(@"^\s*(?:null!?|default!?|\[\s*\])\s*$"),
        Filled = new(@"\{|\[[^\]]*\S[^\]]*\]"), Word = new(@"(?<![\w.])(?:(?<of>[\w.:]+)\.)?(?<name>\w+)\b");

    /// Comments and the insides of strings blanked, every other character and line where it was.
    static string Strip(string code) => Skipped.Replace(code, m => m.Value[0] == '/'
        ? Regex.Replace(m.Value, @"[^\r\n]", " ")
        : "\"" + Regex.Replace(m.Value[1..^1], @"[^\r\n]", "_") + "\"");

    /// Where the text from <paramref name="i"/> ends: at one of <paramref name="ends"/> outside every bracket, or at the bracket that closes it.
    static int End(string s, int i, string ends)
    {
        for (int depth = 0; i < s.Length; i++) {
            if ("([{".Contains(s[i])) depth++;
            else if (")]}".Contains(s[i])) {
                if (--depth < 0) return i;
                if (depth == 0 && ends == "}" && s[i] == '}') return i + 1;
            }
            else if (depth == 0 && ends.Contains(s[i])) return i;
        }
        return i;
    }

    /// What runs at once: the text without the bodies of its lambdas.
    static string Now(string code)
    {
        var o = new StringBuilder();
        for (int i = 0; ;) {
            int j = code.IndexOf("=>", i, StringComparison.Ordinal);
            if (j < 0) return o.Append(code, i, code.Length - i).ToString();
            o.Append(code, i, j - i);
            int k = j + 2;
            while (k < code.Length && char.IsWhiteSpace(code[k])) k++;
            i = k < code.Length && code[k] == '{' ? End(code, k, "}") : End(code, k, ",;");
        }
    }

    static string ClassAt(string s, int at) => Class.Matches(s).TakeWhile(m => m.Index < at).LastOrDefault()?.Groups[1].Value ?? "";
    /// The body after a match that ends in "=>" or "{".
    static string Body(string s, Match m) { int o = m.Index + m.Length; return Now(m.Value.EndsWith("=>", StringComparison.Ordinal) ? s[o..End(s, o, ";")] : s[o..End(s, o - 1, "}")]); }

    /// Every static of these sources that makes a XAML object when its class is touched: "file:line Class.name".
    public static (List<string> Faults, int Read) Look(IEnumerable<(string File, string Code)> sources)
    {
        var all = sources.Select(s => (s.File, Code: Strip(s.Code))).ToList();
        var makers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, s) in all)
            foreach (Match m in Maker.Matches(s)) {
                string body = Body(s, m);
                if (body.TrimStart().StartsWith("get;", StringComparison.Ordinal)) continue;
                if (OfXaml.IsMatch(m.Groups["type"].Value) || (m.Groups["type"].Value != "void" && Makes.IsMatch(body))) makers.Add(ClassAt(s, m.Index) + "." + m.Groups["name"].Value);
            }
        bool Calls(string code, string cls) => Word.Matches(code).Any(m =>
            makers.Contains((m.Groups["of"].Success ? m.Groups["of"].Value.Split('.', ':')[^1] : cls) + "." + m.Groups["name"].Value));

        var faults = new List<string>();
        int read = 0;
        foreach (var (file, s) in all) {
            void Say(Match m, string cls) => faults.Add($"{file}:{s.Take(m.Index).Count(c => c == '\n') + 1} {cls}.{m.Groups["name"].Value}");
            foreach (Match m in Decl.Matches(s)) {
                read++;
                int at = m.Index + m.Length;
                string cls = ClassAt(s, m.Index), value = Now(s[at..End(s, at, ";")]), type = m.Groups["type"].Value.Trim();
                // a list or map of them that starts empty holds none yet
                bool holds = OfXaml.IsMatch(type) && !Late.IsMatch(type) && !Nothing.IsMatch(value) && (!Bag.IsMatch(type) || Filled.IsMatch(value));
                if (holds || Makes.IsMatch(value) || Calls(value, cls)) Say(m, cls);
            }
            foreach (Match m in Ctor.Matches(s)) {
                string cls = ClassAt(s, m.Index), body = Body(s, m);
                if (cls == m.Groups["name"].Value && (Makes.IsMatch(body) || Calls(body, cls))) Say(m, cls);
            }
        }
        return (faults, read);
    }

    static string NativeDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));

    [Fact]
    public void No_static_of_the_app_makes_a_xaml_object_when_its_class_is_first_touched()
    {
        string app = Path.Combine(NativeDir(), "src", "Mantle.App");
        string[] built = { Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar };
        var (faults, read) = Look(Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories).Where(f => !built.Any(f.Contains))
            .Select(f => (Path.GetRelativePath(app, f).Replace('\\', '/'), File.ReadAllText(f))));
        Assert.True(read > 100, $"only {read} statics were read: the check no longer sees them");
        Assert.True(faults.Count == 0, "made when the class is first touched, which may be on the host thread; make it on use instead (static T? _x; static T X => _x ??= new(...)): " + string.Join("; ", faults));
    }

    [Theory]
    // the line that took the start down, and its other forms
    [InlineData("static readonly FontFamily Icons = new(\"Segoe Fluent Icons, Segoe MDL2 Assets\");")]
    [InlineData("internal static readonly SolidColorBrush Clear = new(default(global::Windows.UI.Color));")]
    [InlineData("static Microsoft.UI.Xaml.Media.Brush? a, b = new SolidColorBrush();")]
    [InlineData("static readonly object Any = new Microsoft.UI.Xaml.Media.FontFamily(\"x\");")]
    [InlineData("public static FontFamily Display { get; } = new(\"x\");")]
    [InlineData("public static FontFamily Display { get; } = Font(\"x\"); static FontFamily Font(string key) => new(key);")]
    [InlineData("static readonly object Shown = Other.Plain; } static class Other { public static object Plain => new TextBlock();")]
    [InlineData("static readonly object Shown = Make(); static object Make() { var g = new Grid(); return g; }")]
    [InlineData("static readonly Dictionary<string, Brush> Inks = new() { [\"a\"] = new SolidColorBrush() };")]
    [InlineData("static readonly Brush[] Inks = { new SolidColorBrush(), new SolidColorBrush() };")]
    [InlineData("static readonly List<FontFamily> Fonts = [new(\"a\")];")]
    [InlineData("static readonly Geometry Tick = (Geometry)XamlReader.Load(\"x\");")]
    [InlineData("static readonly Style Flat = (Style)XamlReader.Load(\"x\");")]
    [InlineData("static readonly FontFamily Icons; static Sample() { Icons = new FontFamily(\"x\"); }")]
    [InlineData("public static readonly DependencyProperty P = DependencyProperty.Register(\"P\", typeof(int), typeof(Sample), null);")]
    public void The_check_finds(string bad)
        => Assert.NotEmpty(Look(new[] { ("Sample.cs", "static class Sample {\n    " + bad + "\n}\n") }).Faults);

    [Theory]
    [InlineData("static FontFamily? _icons; static FontFamily Icons => _icons ??= new(\"x\");")]
    [InlineData("static FontFamily? _icons = null; static FontFamily Icons { get { return _icons ??= new(\"x\"); } }")]
    [InlineData("static Style? _flat; static Style Flat() => _flat ??= (Style)XamlReader.Load(\"x\");")]
    [InlineData("static readonly Lazy<FontFamily> Icons = new(() => new FontFamily(\"x\"));")]
    [InlineData("static readonly Func<object> Icons = () => new FontFamily(\"x\");")]
    [InlineData("static readonly Dictionary<string, Brush> Inks = new(StringComparer.Ordinal);")]
    [InlineData("static readonly List<Window> Open = []; // = new FontFamily(\"x\")")]
    [InlineData("static readonly string Words = \"new FontFamily(1)\"; static readonly Thickness Room = new(44, 12, 44, 88);")]
    [InlineData("static object Make() { FontFamily f = new(\"x\"); return f; }")]
    public void The_check_lets_through(string good)
        => Assert.Empty(Look(new[] { ("Sample.cs", "static class Sample {\n    " + good + "\n}\n") }).Faults);
}

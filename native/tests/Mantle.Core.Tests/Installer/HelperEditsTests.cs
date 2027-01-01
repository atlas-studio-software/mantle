using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Mantle.Core.Tests.Installer;

// The helper native ships is sidecar/*.cs with the lines of native-edits.xml. These say that the list still fits those
// sources, and that everything that makes the exe goes through the one script that uses the list.
public class HelperEditsTests
{
    static string Src(params string[] p) => InstallerFiles.Read(new[] { "native", "src", "Mantle.Sidecar" }.Concat(p).ToArray());

    [Fact]
    public void Every_edit_is_in_its_file_exactly_once_and_both_builds_know_the_same_files()
    {
        var root = XDocument.Parse(Src("native-edits.xml")).Root!;
        var edits = root.Elements("edit").ToList();
        Assert.NotEmpty(edits);
        foreach (var e in edits)
        {
            string file = e.Attribute("file")!.Value, find = e.Element("find")!.Value, put = e.Element("replace")!.Value;
            Assert.Equal(1, Regex.Matches(InstallerFiles.Read("sidecar", file), Regex.Escape(find)).Count);
            Assert.DoesNotContain("\n", find);   // what is put there may span lines
            Assert.NotEqual(find, put);
        }
        Assert.Contains(edits, e => e.Element("replace")!.Value.Contains(root.Attribute("proof")!.Value));
        Assert.Equal(edits.Select(e => e.Attribute("file")!.Value).Distinct().OrderBy(x => x, StringComparer.Ordinal),
            Regex.Match(Src("Mantle.Sidecar.csproj"), "<NativeEditedFiles>(.*?)</NativeEditedFiles>").Groups[1].Value.Split(';').OrderBy(x => x, StringComparer.Ordinal));
    }

    /// A sidecar file as native builds it: the edits put in, in the list's order, without // comments.
    static string Edited(string file)
    {
        string s = InstallerFiles.Read("sidecar", file);
        foreach (var e in XDocument.Parse(Src("native-edits.xml")).Root!.Elements("edit").Where(e => e.Attribute("file")!.Value == file))
            s = s.Replace(e.Element("find")!.Value, e.Element("replace")!.Value);
        return Regex.Replace(s, @"(?m)//.*$", "");
    }

    [Fact]
    public void The_first_game_scan_starts_once_and_only_after_the_ready_line()
    {
        string game = Edited("GameMode.cs"), program = Edited("Program.cs");
        Assert.Equal("internal static void WarmScan() {", Assert.Single(Regex.Matches(game, @".*\bWarmScan\(.*")).Value.Trim());   // where it is made, and no call
        Assert.Single(Regex.Matches(program, @"\bWarmScan\("));
        int table = program.IndexOf("var featureTable = Features.Table;", StringComparison.Ordinal), scan = program.IndexOf("GameMode.WarmScan();", StringComparison.Ordinal);
        int ready = program.IndexOf("Emit(Json.Obj(\"ev\", \"ready\"", StringComparison.Ordinal);
        Assert.True(0 < table && table < ready && ready < scan, $"table {table}, ready {ready}, scan {scan}");
        // the very next statements after the ready line, so no start that says ready goes without it (--passive too)
        Assert.Matches(@"^Emit\(Json\.Obj\(""ev"", ""ready""[^\n]*\);\s*ReportDpi\(\); ShellState\.SayLeftNote\(\); GameMode\.WarmScan\(\); Desktops\.Warm\(\);", program[ready..]);
        Assert.DoesNotContain(Directory.GetFiles(Path.Combine(InstallerFiles.Repo(), "sidecar"), "*.cs"),
            f => Path.GetFileName(f) is not ("GameMode.cs" or "Program.cs") && File.ReadAllText(f).Contains("GameMode.WarmScan"));
    }

    [Fact]
    public void The_tray_listing_reads_with_the_COM_client_and_a_click_with_the_managed_one()
    {
        string tray = Edited("TrayUia.cs");
        string Body(string from) { int at = tray.IndexOf(from, StringComparison.Ordinal); Assert.True(at > 0, from); return tray[at..tray.IndexOf("\n    }", at, StringComparison.Ordinal)]; }
        Assert.Contains("fresh = ReadButtonsCom(tray, out why);", Body("static List<Button> CachedButtons("));
        string click = Body("public static string Click(");      // it needs Button.Element, which only ReadButtons fills
        Assert.Contains("ReadButtons(tray, out why)", click);
        Assert.DoesNotContain("ReadButtonsCom", click);
        Assert.Contains("return ReadButtons(tray, out why);", Body("static List<Button> ReadButtonsCom("));   // no COM client: the old way
    }

    [Fact]
    public void The_desktops_warm_up_starts_once_and_not_while_the_command_table_is_built()
    {
        string desktops = Edited("Desktops.cs");
        const string warm = "VdCom.Run(delegate { VdCom.Doc(); VdCom.Mgr(); return null; }, 5000);";
        Assert.Single(Regex.Matches(desktops, Regex.Escape(warm)));
        int made = desktops.IndexOf("internal static void Warm()", StringComparison.Ordinal), run = desktops.IndexOf(warm, StringComparison.Ordinal);
        int register = desktops.IndexOf("public static void Register(FeatureTable t)", StringComparison.Ordinal);
        Assert.True(0 < made && made < run && run < register, $"made {made}, run {run}, register {register}");   // in Warm, not in Register
        Assert.Single(Regex.Matches(Edited("Program.cs"), @"\bDesktops\.Warm\("));                                // right after the ready line: the fact above
    }

    [Fact]
    public void The_key_list_native_ships_has_six_names_and_nothing_else()
    {
        string keys = Edited("Keys.cs");
        Assert.Equal(new[] { "win+a", "win+n", "win+d", "win+k", "win+v", "win+p" }, Regex.Matches(keys, "case \"([^\"]*)\":").Select(m => m.Groups[1].Value));
        Assert.Single(Regex.Matches(keys, @"default:\s*return false;"));
    }

    [Theory]
    [InlineData("native", "installer", "build-installer.ps1")]
    [InlineData("native", "tools", "publish.ps1")]
    [InlineData("native", "tools", "ci.ps1")]
    public void Whatever_makes_the_helper_uses_the_one_script_with_the_edits(params string[] path)
    {
        string code = Regex.Replace(InstallerFiles.Read(path), @"(?m)^\s*#.*$", "");
        Assert.Contains("build-helper.ps1", code);
        Assert.DoesNotMatch(@"sidecar[\\/]build\.ps1", code);
    }
}

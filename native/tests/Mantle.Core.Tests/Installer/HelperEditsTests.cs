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
            Assert.DoesNotContain("\n", find + put);
            Assert.NotEqual(find, put);
        }
        Assert.Contains(edits, e => e.Element("replace")!.Value.Contains(root.Attribute("proof")!.Value));
        Assert.Equal(edits.Select(e => e.Attribute("file")!.Value).Distinct().OrderBy(x => x, StringComparer.Ordinal),
            Regex.Match(Src("Mantle.Sidecar.csproj"), "<NativeEditedFiles>(.*?)</NativeEditedFiles>").Groups[1].Value.Split(';').OrderBy(x => x, StringComparer.Ordinal));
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

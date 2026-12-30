using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Platform;

/// A picture is found by its file's name, whatever is in it.
public class PictureSourceTests
{
    [Theory]
    [InlineData("Song #1.png")]
    [InlineData("100% real.png")]
    [InlineData("a%20b.png")]
    [InlineData("50%25#%23.png")]
    [InlineData("50%41.png")]
    [InlineData("#.png")]
    [InlineData("plus + and & semi; [1] {2} ~'`^=,.png")]
    [InlineData("Été 夏 \U0001F600.png")]
    public void Every_legal_name_leads_to_its_own_file(string name)
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-picture-unit #1 %41 " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, name);
            File.WriteAllText(file, "this one");
            // what a name is turned into when it is read as an address
            foreach (string wrong in new[] { name.Split('#')[0], Uri.UnescapeDataString(name) })
                if (wrong.Length > 0 && wrong != name) File.WriteAllText(Path.Combine(dir, wrong), "another");

            Assert.Equal(file, PictureSource.FileOf(file));
            Assert.Equal("this one", File.ReadAllText(PictureSource.FileOf(PictureSource.AddressOf(file))!));
            Assert.Equal(file, new Uri(PictureSource.AddressOf(file)).LocalPath);   // how the Files window reads it
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData(@"C:\t\a%41 #1.png", "file:///C:/t/a%2541%20%231.png")]
    [InlineData(@"\\box\share\a%41 #1.png", "file://box/share/a%2541%20%231.png")]
    public void An_address_leads_back_to_its_path(string path, string address)
    {
        Assert.Equal(address, PictureSource.AddressOf(path));
        Assert.Equal(path, PictureSource.FileOf(address));
        Assert.Equal(path, new Uri(address).LocalPath);
    }

    [Theory]
    [InlineData(@"\\box\share\a #1.png", @"\\box\share\a #1.png")]
    [InlineData("C:/t/a #1.png", "C:/t/a #1.png")]
    [InlineData("file:///C:/t/a%20%231.png", @"C:\t\a #1.png")]
    [InlineData("FILE:///C:/t/a #1.png", @"C:\t\a #1.png")]          // an app that did not escape it
    [InlineData("file://box/share/a.png", @"\\box\share\a.png")]
    [InlineData("a.png", null)]
    [InlineData(@"\a.png", null)]
    [InlineData("ms-appx:///a.png", null)]
    [InlineData("https://example.com/a.png", null)]
    [InlineData("data:image/png;base64,AAAA", null)]
    [InlineData("file:", null)]
    [InlineData(" ", null)]
    [InlineData(null, null)]
    public void An_address_is_a_file_only_when_it_says_so(string? src, string? file) => Assert.Equal(file, PictureSource.FileOf(src));

    /// XAML's own loader takes an address; handed a path it opens another file, or none. Nothing in the app gives it one but PictureFile.
    [Fact]
    public void No_window_hands_a_path_to_the_loader_of_addresses()
    {
        DirectoryInfo? d = new(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "src", "Mantle.App"))) d = d.Parent;
        Assert.NotNull(d);
        string app = Path.Combine(d.FullName, "src", "Mantle.App");
        string[] files = Directory.GetFiles(app, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\", StringComparison.Ordinal) && !f.Contains(@"\bin\", StringComparison.Ordinal)).ToArray();
        Assert.True(files.Length > 100, files.Length + " source files were found");
        var way = new Regex(@"\bUriSource\s*=|new\s+(BitmapImage|SvgImageSource)\(\s*[^)\s]", RegexOptions.CultureInvariant);
        List<string> found = files.Where(f => way.IsMatch(File.ReadAllText(f))).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "PictureFile.cs" }, found);
    }
}

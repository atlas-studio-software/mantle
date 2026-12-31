using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Xunit;

namespace Mantle.Core.Tests.Data;

public class StoresWrittenTests
{
    static string[] Names => DataFileSpecs.All.Select(s => s.Name).Where(n => !n.Contains('*')).Take(2).ToArray();

    [Fact]
    public async Task Every_write_asked_of_any_open_file_has_landed()
    {
        using var d = new TestDir("written");
        using var stores = new Stores(d.Path, new SafeFile(WriteGate.Scratch(d.Path)), new ListLog());
        var open = Names.Select(n => (JsonStore)stores.Open(n)).ToArray();
        Assert.Equal(2, open.Length);
        for (int i = 1; i <= 20; i++) foreach (var s in open) _ = s.UpdateBehind(o => o["n"] = i);
        await stores.WrittenAsync().WaitAsync(TimeSpan.FromSeconds(30));
        foreach (var (s, name) in open.Zip(Names))
        {
            Assert.Equal(0, s.WritesBehind);
            Assert.Equal(20.0, (double)JsJson.Parse(File.ReadAllText(d.File(name)))!["n"]!);
        }
    }

    [Fact]
    public async Task With_nothing_under_way_it_is_done_and_writes_nothing()
    {
        using var d = new TestDir("written-none");
        using var stores = new Stores(d.Path, new SafeFile(WriteGate.Scratch(d.Path)), new ListLog());
        Assert.True(stores.WrittenAsync().IsCompletedSuccessfully);
        foreach (var n in Names) stores.Open(n);
        await stores.WrittenAsync();
        Assert.Empty(Directory.GetFiles(d.Path, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_refused_write_ends_it_too()
    {
        using var d = new TestDir("written-never");
        using var stores = new Stores(d.Path, new SafeFile(WriteGate.Never("test")), new ListLog());
        _ = ((JsonStore)stores.Open(Names[0])).UpdateBehind(o => o["n"] = 1);
        await stores.WrittenAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Empty(Directory.GetFiles(d.Path, "*", SearchOption.AllDirectories));
    }
}

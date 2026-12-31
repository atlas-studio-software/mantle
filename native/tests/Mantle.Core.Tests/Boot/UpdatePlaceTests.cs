using System.IO;
using Mantle.Core.Boot;
using Xunit;

namespace Mantle.Core.Tests.Boot;

/// Which copy of Mantle may install its own updates, and where it keeps one.
public class UpdatePlaceTests
{
    const string Local = @"C:\Users\somebody\AppData\Local", Data = @"D:\run\data", Hook = @"D:\run\hook.json";
    static readonly string Home = Path.Combine(Local, "Programs", "Mantle"), Real = Path.Combine(Local, "Mantle Update");

    static string? Ask(string? dir = null, string local = Local, bool installed = true, bool live = true, bool test = false, string? hook = null, string data = Data)
        => UpdatePlace.Folder(dir ?? Home, local, installed, live, test, hook, data);

    [Fact]
    public void The_copy_the_setup_made_uses_the_folder_beside_the_programs_when_it_is_live()
    {
        Assert.Equal(Real, Ask());
        Assert.Equal(Real, Ask(Home + @"\"));
        Assert.Equal(Real, Ask(Home.ToUpperInvariant()));
    }

    [Fact]
    public void Every_other_copy_only_says_that_there_is_a_new_version()
    {
        Assert.Null(Ask(installed: false));                       // a build in a developer's folder
        Assert.Null(Ask(live: false));
        Assert.Null(Ask(@"D:\Tools\Mantle"));                     // the setup's files, copied somewhere else
        Assert.Null(Ask(Home + ".old"));                          // what the setup renames the last copy to
        Assert.Null(Ask(Path.Combine(Home, "tools")));
        Assert.Null(Ask(local: ""));
        Assert.Null(Ask(local: "Local"));
    }

    [Fact]
    public void A_live_run_does_not_care_what_the_test_hook_says()
    {
        Assert.Equal(Real, Ask(hook: Hook));
        Assert.Null(Ask(@"D:\build", installed: false, hook: Hook));
    }

    [Fact]
    public void A_test_run_has_its_own_folder_and_only_with_the_hook()
    {
        Assert.Equal(Path.Combine(Data, "Mantle Update"), Ask(live: false, test: true, hook: Hook));
        Assert.Null(Ask(live: false, test: true));
        Assert.Null(Ask(live: false, test: true, hook: " "));
        Assert.Null(Ask(live: false, test: true, hook: Hook, data: "data"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_test_run_never_gets_the_real_folder(bool live)
    {
        Assert.NotEqual(Real, Ask(live: live, test: true, hook: Hook));
        Assert.Null(Ask(live: live, test: true));
        Assert.Null(Ask(live: live, test: true, hook: Hook, data: Local));
        Assert.Null(Ask(live: live, test: true, hook: Hook, data: Local.ToUpperInvariant() + @"\"));
    }
}

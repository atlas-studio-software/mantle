using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Args;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Look;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

public class WindowsFollowTests
{
    sealed class Fake : IWindowsPictures
    {
        public readonly List<string> Calls = new();
        public WindowsPicture Wall = new(true, @"X:\old.jpg", "fit"), Lock = new(true, @"X:\old.jpg");
        public (bool, string, string) Answer = (true, "", "");
        static string N(bool l) => l ? "lock" : "wall";
        public Task<WindowsPicture> ReadAsync(bool l) { Calls.Add("read " + N(l)); return Task.FromResult(l ? Lock : Wall); }
        public Task<(bool Ok, string Reason, string Note)> SetAsync(bool l, string f)
        {
            Calls.Add($"set {N(l)} {Path.GetFileName(f)}");
            if (Answer.Item1) { if (l) Lock = new(true, f); else Wall = new(true, f, "fill"); }
            return Task.FromResult(Answer);
        }
    }

    static readonly DesktopPick Photo = new("p", "picture", "A photo", @"X:\lib\p.jpg"), Video = new("v", "video", "A video", @"X:\lib\v.mp4");
    static DesktopOutcome Shared(string what = "published", string still = @"X:\look\still-1.jpg") => new(what, 1, null, still);

    static (Fake F, WindowsFollow W, List<string> Log, List<int> Moved) Make(string? leftAlone = null, bool lockToo = true)
    {
        var f = new Fake(); var log = new List<string>(); var moved = new List<int>();
        return (f, new WindowsFollow(f, () => leftAlone, () => lockToo, () => moved.Add(1), log.Add), log, moved);
    }

    [Fact]
    public async Task A_live_run_that_is_alone_reads_first_and_sets_a_picture_once()
    {
        var (f, w, log, moved) = Make();
        await w.After(Photo, Shared());
        Assert.Equal(new[] { "read wall", "set wall p.jpg", "read lock", "set lock p.jpg" }, f.Calls);
        Assert.Single(moved);
        Assert.Equal(new[] { "Windows' wallpaper matches", "The lock screen matches" }, log);
        f.Calls.Clear();
        await w.After(Photo, Shared("same"));      // also what Explorer's own "the wallpaper changed" comes to
        Assert.Empty(f.Calls);
        // the next start: Windows shows it already
        var again = new WindowsFollow(f, () => null, () => true, () => moved.Add(2), log.Add);
        await again.After(Photo, Shared("adopted"));
        Assert.Equal(new[] { "read wall", "read lock" }, f.Calls);
        Assert.Single(moved);
    }

    [Fact]
    public async Task A_video_or_a_picture_in_another_fit_is_set_as_its_still()
    {
        var (f, w, _, _) = Make(lockToo: false);
        await w.After(Video, Shared());
        await w.After(Photo with { Variant = "contain 1 0 1 1" }, Shared(still: @"X:\look\still-2.jpg"));
        Assert.Equal(new[] { "set wall still-1.jpg", "set wall still-2.jpg" }, f.Calls.Where(c => c.StartsWith("set")));
        Assert.DoesNotContain(f.Calls, c => c.Contains("lock"));
    }

    [Fact]
    public async Task Nothing_is_set_for_Windows_own_picture_or_when_nothing_was_shared()
    {
        var (f, w, _, _) = Make();
        await w.After(new DesktopPick("windows:0123456789ab", "picture", "Windows wallpaper", @"X:\w.jpg"), Shared());
        await w.After(null, Shared());
        await w.After(Photo, new DesktopOutcome("kept", null, "a game", null));
        await w.After(Photo, new DesktopOutcome("failed", null, "no", null));
        Assert.Empty(f.Calls);
    }

    [Fact]
    public async Task A_failure_is_said_without_a_path_and_tried_again()
    {
        var (f, w, log, moved) = Make(lockToo: false);
        f.Answer = (false, @"C:\Pictures\cat.jpg is in use", "");
        await w.After(Photo, Shared());
        await w.After(Photo, Shared("same"));
        Assert.Equal(2, f.Calls.Count(c => c.StartsWith("set")));
        Assert.Empty(moved);
        Assert.StartsWith("Windows' wallpaper was not changed: ", Assert.Single(log));
        Assert.DoesNotContain("cat", log[0]);
        f.Answer = (true, "", "");
        await w.After(Photo, Shared("same"));
        Assert.True(w.Wallpaper.Ok);
    }

    /// Every kind of run there is: only one of them reaches Windows.
    [Theory]
    [InlineData("--live", true, null, true)]
    [InlineData("--live", true, "another Mantle is the shell", false)]
    [InlineData("--live", false, null, false)]
    [InlineData("--live --no-desktop", true, null, false)]
    [InlineData("--test --profile-name=lane-a", true, null, false)]
    [InlineData("--test --profile-name=lane-a", false, null, false)]
    [InlineData("", true, null, false)]
    public async Task Only_a_live_run_that_is_alone_ever_calls_Windows(string line, bool user, string? refused, bool calls)
    {
        var args = LaunchArgs.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        string mine = Path.Combine(Path.GetTempPath(), "wf-" + Guid.NewGuid().ToString("N"));
        // the user's folders, by name only: nothing is read or written there
        string? env(string n) => n == "APPDATA" ? mine : null;
        var paths = user ? DataPaths.Resolve(LaunchArgs.Parse(new[] { "--live" }), env, mine) : DataPaths.Resolve(LaunchArgs.Parse(new[] { "--test", "--profile-name=lane-a" }), env, mine);
        Assert.Equal(user, paths.IsUserProfile);
        var f = new Fake(); var log = new List<string>();
        var w = new WindowsFollow(f, () => WindowsFollow.LeftAlone(args, paths, refused), () => true, () => { }, log.Add);
        await w.After(Photo, Shared());
        Assert.Equal(calls, f.Calls.Count > 0);
        if (!calls) Assert.Equal(new[] { "Test run: Windows' wallpaper is left alone", "Test run: the lock screen is left alone" }, log);
    }
}

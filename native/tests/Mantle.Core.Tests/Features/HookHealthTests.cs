using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Platform;
using Mantle.Core.State;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features;

// SC-126 (lib/hook-health.js, lane r17-wintap): the rearm on every wake and unlock, and the hook word that says whether
// the keyboard hook came back.
public class HookHealthTests
{
    sealed class Kit
    {
        public readonly FakePlatform P = new();
        public readonly TestHub Hub = new();
        public readonly List<string> Lines = new();
        public string? Blocked;
        public readonly HookHealth H;
        public Kit()
        {
            P.SetStatus(PlatformState.Ok, "running");
            P.Answer("hotkey", "{\"keyboard\":true,\"popwatch\":false,\"installed\":true}");
            H = new HookHealth(P, Hub, Lines.Add, () => Blocked);
        }
    }

    [Fact]
    public async Task SC126_a_wake_asks_the_sidecar_to_rearm_with_its_reason_in_2_s()
    {
        var k = new Kit();
        Assert.True(await k.H.RearmAsync("the PC woke from sleep"));
        var c = Assert.Single(k.P.Calls);
        Assert.Equal("hotkey", c.Verb);
        Assert.Contains("\"op\":\"rearm\"", c.ArgsJson);
        Assert.Contains("\"why\":\"the PC woke from sleep\"", c.ArgsJson);
        Assert.DoesNotContain("winTap", c.ArgsJson);   // a rearm never switches the Win tap on or off
        Assert.Equal(HookHealth.RearmTimeout, c.Timeout);
        Assert.Equal(System.TimeSpan.FromMilliseconds(2000), c.Timeout);
        Assert.True(await k.H.RearmAsync(new string('x', 200)));
        Assert.Contains("\"why\":\"" + new string('x', 80) + "\"", k.P.Calls[1].ArgsJson);   // capped at 80, as the sidecar caps it
    }

    [Fact]
    public async Task SC126_a_blocked_or_failing_rearm_is_one_log_line_and_never_throws()
    {
        var k = new Kit { Blocked = "the sidecar is not running" };
        Assert.False(await k.H.RearmAsync("the screen was unlocked"));
        Assert.Empty(k.P.Calls);
        Assert.Contains(k.Lines, l => l == "hook health: the hooks were not re-installed (the screen was unlocked): the sidecar cannot be asked (the sidecar is not running)");
        var f = new Kit();
        f.P.Handle("hotkey", _ => PlatformReply.Fail(PlatformOutcome.Failed, "timed out"));
        Assert.False(await f.H.RearmAsync("the PC woke from sleep"));
        Assert.Contains(f.Lines, l => l == "hook health: could not ask the sidecar to re-install its hooks (the PC woke from sleep): timed out");
    }

    [Fact]
    public void SC126_a_failed_reinstall_takes_the_Win_key_piece_until_a_healthy_word_puts_the_normal_words_back()
    {
        var k = new Kit();
        k.P.Raise("switcher", "{\"op\":\"hook\",\"healthy\":true,\"winTap\":true}");   // healthy and never broken: no change
        Assert.Equal(ShellState.NotStartedYet, k.Hub.Current.Hotkey.Reason);
        k.P.Raise("switcher", "{\"op\":\"hook\",\"healthy\":false,\"health\":\"Windows dropped Mantle's keyboard hook and refused to put it back\"}");
        Assert.True(k.H.Broken);
        Assert.False(k.Hub.Current.Hotkey.WinTap);
        Assert.Equal("Windows dropped Mantle's keyboard hook and refused to put it back", k.Hub.Current.Hotkey.Reason);
        k.P.Raise("switcher", "{\"op\":\"hook\",\"healthy\":true,\"winTap\":true}");
        Assert.False(k.H.Broken);
        Assert.True(k.Hub.Current.Hotkey.WinTap);
        Assert.Equal(HookHealth.PutBack, k.Hub.Current.Hotkey.Reason);
        Assert.Equal("a tap of the Win key opens the Mantle launcher (the keyboard hook was put back)", HookHealth.PutBack);
    }

    [Fact]
    public void SC126_back_without_the_tap_says_so_and_other_words_are_ignored()
    {
        var k = new Kit();
        k.P.Raise("switcher", "{\"op\":\"hook\",\"healthy\":false}");
        Assert.Equal(HookHealth.DroppedWords, k.Hub.Current.Hotkey.Reason);
        k.P.Raise("switcher", "{\"op\":\"open\",\"healthy\":true,\"winTap\":true}");   // not a hook word
        k.P.Raise("switcher", "{\"op\":\"hook\"}");                                    // no healthy flag
        Assert.True(k.H.Broken);
        k.P.Raise("switcher", "{\"op\":\"hook\",\"healthy\":true,\"winTap\":false}");
        Assert.False(k.Hub.Current.Hotkey.WinTap);
        Assert.Equal("the keyboard hook is back, but the Win key tap is off, so the Win key opens Windows' Start", k.Hub.Current.Hotkey.Reason);
    }
}

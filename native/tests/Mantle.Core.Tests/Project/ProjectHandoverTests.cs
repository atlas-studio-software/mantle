using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.OnTop;
using Mantle.Core.Features.Project;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Project;

/// <summary>
/// PKG-048: a Win+P whose pop-up could not come up is pressed for Windows' own panel, once; what came of it is in the log,
/// and when that opened nothing either the user is told once. The platform is a fake, so no key is ever pressed.
/// </summary>
public class ProjectHandoverTests
{
    static async Task Yield() { for (int i = 0; i < 20; i++) await Task.Yield(); }
    static void Pass(Rig r, int ms) { for (int i = 0; i < ms; i += 50) r.Time.AdvanceMs(50); }
    static int Keys(Rig r) => r.Platform.Calls.Count(c => c.Verb == "keys");
    static JsonElement[] Notices(Rig r) => r.Events.Published.Where(e => e.Name == ProjectFeature.NoticeEvent).Select(e => (JsonElement)e.Payload!).ToArray();

    static void T(Func<Rig, Task> body) => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time, false);
        r.Platform.Start();
        r.Platform.Answer("hotkey", "{\"ok\":true}").Answer("keys", "{}")
            .Answer("sysdisplay.project", "{\"current\":\"internal\",\"connected\":1,\"available\":[\"internal\"],\"unavailable\":{},\"pending\":null}");
        r.Host.Load(new[] { FeatureDescriptor.Of(typeof(ProjectFeature).GetCustomAttribute<FeatureAttribute>()!, () => new ProjectFeature(new ProjectFeature.Host(new HostClock(time), null))) });
        await r.Host.Installed;
        Pass(r, 2600);
        await Yield();
        await r.Bus.CallAsync("project.ready", new JsonObject { ["ok"] = true }, "test");
        Pass(r, 200);
        await Yield();
        await body(r);
    });

    /// Win+P, and the window that should come up breaks.
    static async Task Break(Rig r)
    {
        r.Platform.Raise("chord", "{\"chord\":\"Win+P\"}");
        await r.Bus.CallAsync("project.failed", new JsonObject { ["why"] = "could not make its window" }, "test");
        await Yield();
    }

    [Fact]
    public void Windows_own_opened_so_the_log_says_it_and_nobody_is_told() => T(async r =>
    {
        await Break(r);
        Pass(r, 5000); await Yield();
        Assert.Equal(1, Keys(r));
        Assert.True(r.Logged("Windows' Project panel was opened instead"));
        Assert.Empty(Notices(r));
    });

    [Theory]
    [InlineData(PlatformOutcome.Failed, "combo not allowed", ProjectFeature.KeysRefused)]
    [InlineData(PlatformOutcome.Failed, "Windows accepted only 0 of the 4 keystrokes for win+p (Win32 error 5)", ProjectFeature.KeysRefused)]
    [InlineData(PlatformOutcome.TimedOut, "no answer in 3000 ms", ProjectFeature.KeysNoAnswer)]
    [InlineData(PlatformOutcome.Refused, "the helper is down", ProjectFeature.KeysNoAnswer)]
    public void Nothing_opened_so_it_is_said_once_in_plain_words(PlatformOutcome outcome, string error, string reason) => T(async r =>
    {
        r.Platform.Handle("keys", _ => PlatformReply.Fail(outcome, error));
        await Break(r);
        Pass(r, 10000); await Yield();
        Assert.Equal(1, Keys(r));                                         // never tried again
        Assert.True(r.Logged($"Windows' Project panel did not open either ({outcome}: {error})"));
        Assert.False(r.Logged("was opened instead"));
        var said = OnTopToast.Read(Assert.Single(Notices(r)))!;            // read as the result pop-up reads it
        Assert.Equal((ProjectFeature.NothingOpened, reason, false, "warn", OnTopToast.LookDid), (said.Text, said.Line, said.LineIsHint, said.Tone, said.Did));
        Assert.Equal("Project did not open", said.Text);
        Assert.DoesNotContain("win+p", said.Line);
        Assert.DoesNotContain("Win32", said.Line);
    });

    [Fact]
    public void Stopped_before_the_answer_it_says_nothing_more() => T(async r =>
    {
        r.Platform.Handle("keys", _ => PlatformReply.Fail(PlatformOutcome.Failed, "blocked"));   // it would be told, had it not stopped
        var answer = r.Platform.Hold("keys");
        await Break(r);
        Pass(r, 300); await Yield();
        Assert.Equal(1, Keys(r));
        await r.Host.StopAllAsync("quit");
        answer();
        await Yield(); Pass(r, 1000); await Yield();
        Assert.False(r.Logged("Windows' Project panel"));
        Assert.Empty(Notices(r));
    });

    [Fact]
    public void Stopped_before_the_press_it_presses_nothing() => T(async r =>
    {
        await Break(r);
        await r.Host.StopAllAsync("quit");
        Pass(r, 1000); await Yield();
        Assert.Equal(0, Keys(r));
        Assert.Empty(Notices(r));
    });

    /// The hook has given Win+P back before the press for Windows' own goes out.
    [Fact]
    public void The_chord_is_back_with_Windows_before_the_press() => T(async r =>
    {
        await r.HookTakesAll().Host.ApplyLiveAsync();
        Assert.Contains("Win+P", r.LastHotkeyJson);
        await Break(r);
        for (int i = 0; i < 10; i++) { Pass(r, 50); await Yield(); }
        var calls = r.Platform.Calls.Where(c => c.Verb is "hotkey" or "keys").ToArray();
        Assert.Equal("keys", calls[^1].Verb);
        Assert.Equal("hotkey", calls[^2].Verb);
        Assert.Same(r.LastHotkey, calls[^2]);
        Assert.DoesNotContain("Win+P", r.LastHotkeyJson);
    });
}

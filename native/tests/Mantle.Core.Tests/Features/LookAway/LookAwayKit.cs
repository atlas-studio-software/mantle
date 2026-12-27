using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.LookAway;
using Mantle.Core.Features.Unfold;
using Mantle.Core.Platform;
using Mantle.Core.State;
using Xunit;

namespace Mantle.Core.Tests.Features.LookAway;

/// <summary>One start of the made-up camera. It answers at once unless told not to.</summary>
internal sealed class FakeLookCamera : ILookCamera
{
    private Action<LookNews> _say = static _ => { };
    public (int W, int H, int Hz)? Asked;
    public readonly List<int> Rates = [];
    public bool Stopped, Ended;
    public bool Opens = true, LetsGo = true, Releases = true;

    public void Start(int width, int height, int hz, Action<LookNews> say)
    {
        (Asked, _say) = ((width, height, hz), say);
        if (Opens) Watching();
    }

    public void Rate(int hz) => Rates.Add(hz);

    public void Stop()
    {
        if (Stopped) return;
        Stopped = true;
        if (LetsGo) End();
    }

    public LookStats Stats => new(10, 5, 0, 3.1, 4.6);

    public void Watching() => _say(new(LookSay.Watching, Video: new(320, 240, 10)));
    public void See(Sight s) => _say(new(LookSay.Seen, s));
    public void Fail(string why) { _say(new(LookSay.Failed, Reason: why)); End(); }
    public void End() { if (Ended) return; Ended = true; _say(new(LookSay.Stopped, Released: Releases)); }
}

/// <summary>A made-up screen cover: up and down at once unless held.</summary>
internal sealed class FakeCover(ScreenCover cover) : ICoverProvider
{
    public readonly List<string> Did = [];
    public string? Refuses, Clings;
    public int Most = int.MaxValue;   // asked to go more often than this: it lets go, so that a loop ends
    public bool Covered { get; private set; }
    public string? By { get; private set; }
    public TaskCompletionSource? Hold;

    public async Task<CoverAnswer> CoverAsync(string? from)
    {
        Did.Add("cover " + from);
        if (Refuses is { } no) return CoverAnswer.No(no);
        (Covered, By) = (true, from);
        cover.Notify();
        if (Hold is { } h) await h.Task;
        return Covered ? new(true) : CoverAnswer.No("it was revealed before it sat blurred");
    }

    public Task<CoverAnswer> RevealAsync(string? from)
    {
        Did.Add("reveal " + from);
        if (Clings is { } no && Reveals < Most) return Task.FromResult(CoverAnswer.No(no));
        Drop();
        return Task.FromResult(new CoverAnswer(true));
    }

    /// Input, the 15 minutes, a lost window: it goes without being asked.
    public void Drop() { if (!Covered) return; (Covered, By) = (false, null); cover.Notify(); }

    public int Covers => Did.Count(d => d.StartsWith("cover", StringComparison.Ordinal));
    public int Reveals => Did.Count(d => d.StartsWith("reveal", StringComparison.Ordinal));
}

/// <summary>The feature on the feature host's rig, with a made-up camera, cover and Windows. No real one is ever touched.</summary>
internal sealed class LookBench
{
    public const string Name = "lookaway";
    public static readonly Sight Face = new(true, 0.9, 0, 0, 0.4), Turned = new(true, 0.9, 60, 0, 0.4), Nobody = Sight.Nobody;

    public readonly Rig R;
    public readonly List<FakeLookCamera> Cams = [];
    public readonly ScreenCover Cover = new();
    public readonly FakeCover Blur;
    public readonly SessionSignals Session = new();
    public IDisposable? Provided;
    public Action<FakeLookCamera> Setup = static _ => { };
    public bool NoCamera, FullScreen, Self;
    public bool? Locked;
    public int Others;
    public string? UseError;
    public long? InputAt;
    public Exception? MakeThrows;

    private LookBench(ManualTime time, bool test) { R = new Rig(time, test); Blur = new FakeCover(Cover); Provided = Cover.Provide(Blur); }

    /// A live rig (its foreground answer is made up), switched on, watching, unless <paramref name="before"/> changes that.
    public static void Run(Func<LookBench, Task> body, bool test = false, bool on = true, Action<LookBench>? before = null) => HostLoop.Run(async (_, time) =>
    {
        var b = new LookBench(time, test);
        b.R.Platform.Start();
        b.R.Platform.Handle("foreground", _ => PlatformReply.Success(FeatureOptions.Parse($"{{\"fullscreen\":{(b.FullScreen ? "true" : "false")},\"exe\":\"secret.exe\",\"title\":\"Secret title\"}}")));
        before?.Invoke(b);
        var host = new LookAwayFeature.Host(NoCamera: "no camera in this test", Clock: new HostClock(time), Cover: b.Cover, Session: b.Session,
            Locked: () => b.Locked, SinceInputMs: () => b.InputAt is { } at ? b.Now - at : null, OthersUse: () => new CameraUse(b.Others, b.Self, b.UseError));
        Func<ILookCamera>? make = b.NoCamera ? null : () =>
        {
            if (b.MakeThrows is { } e) throw e;
            var c = new FakeLookCamera();
            b.Setup(c);
            b.Cams.Add(c);
            return c;
        };
        b.R.Host.Load([FeatureDescriptor.Of(typeof(LookAwayFeature).GetCustomAttribute<FeatureAttribute>()!, () => new LookAwayFeature(host, make), LookAwayFeature.Options)]);
        await b.R.Host.Installed;
        if (on) b.R.Host.SetEnabled(Name, true, "test");
        await b.Settle();
        await body(b);
    });

    public long Now => (long)R.Time.GetElapsedTime(0, R.Time.GetTimestamp()).TotalMilliseconds;
    public FakeLookCamera Cam => Cams[^1];
    public FeaturePiece Piece => R.Hub.Piece(Name);
    public (bool Ok, string? Reason) Health => (Piece.Ok, Piece.Reason);

    public async Task Settle() { for (int i = 0; i < 12; i++) await Task.Yield(); }

    public async Task Wait(int ms)
    {
        for (int left = ms; left > 0; left -= 50) { R.Time.AdvanceMs(Math.Min(50, left)); await Settle(); }
    }

    /// Nothing of look-away waits for a time. The feature host waits once itself after a switch, so that passes first;
    /// anything that arms itself again is still there after it.
    public async Task NothingTicks() { await Wait(500); Assert.Equal(0, R.Time.PendingTimers); }

    /// He is seen like this for so long, four pictures a second.
    public async Task See(Sight s, int ms)
    {
        for (int left = ms; left > 0; left -= 250) { if (Cams.Count > 0 && !Cam.Stopped) Cam.See(s); await Wait(Math.Min(250, left)); }
    }

    /// Past the warm-up, his usual pose learned.
    public Task Learn() => See(Face, 3000);

    /// Learned, then away until the blur is up.
    public async Task Blurred() { await Learn(); await See(Nobody, 2000); Assert.True(Blur.Covered); }

    public async Task<JsonElement> Status() => (await R.Bus.CallAsync("lookaway.status")).Result;

    public async Task Option(string key, JsonNode v)
    {
        await R.Host.SetOptionAsync(Name, key, FeatureOptions.Parse(v.ToJsonString()), "test");
        await Settle();
    }

    public Task Power(string what) { R.Platform.Raise("unfold", $"{{\"what\":\"{what}\"}}"); return Settle(); }
    public Task Lock(bool on) { Session.Raise(on); return Settle(); }
    public Task Switch(bool on) { R.Host.SetEnabled(Name, on, "test"); return Settle(); }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Unfold;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Unfold;

/// <summary>The overlay windows on paper: they remember what they were told and answer as the test says. Nothing is ever shown.</summary>
public sealed class FakeWindows : IUnfoldWindows
{
    public sealed record Told(string Display, UnfoldOp Op, bool Reduced, ScreenPicture? Picture, int Grey, bool WasUp);

    readonly List<(UnfoldOp Op, TaskCompletionSource<UnfoldAnswer> Tcs)> _waiting = new();
    public List<UnfoldDisplay> Displays = new() { new("1", 0, 0, 192, 108) };
    List<UnfoldDisplay> _made = new();
    public List<Told> Orders { get; } = new();
    /// These orders are never answered by themselves.
    public HashSet<UnfoldOp> Mute { get; } = new();
    public Func<UnfoldDisplay, UnfoldOrder, UnfoldAnswer> Say = Usual;
    public string? OnTop;
    /// The UI thread hangs: a hide is asked for and never happens.
    public bool Hung, Dead;
    /// This many times a window taken away is back at once.
    public int Stubborn;
    public int Syncs, Shows, Hides, Vanishes, Closes;

    public static readonly UnfoldStats Clean = new(66, 16.7, 0);
    public static UnfoldAnswer Usual(UnfoldDisplay d, UnfoldOrder o) => o.Op != UnfoldOp.Play ? UnfoldAnswer.Done
        : o.Picture == null ? new UnfoldAnswer { Technique = "fade" } : new UnfoldAnswer { Played = true, Technique = "full", Stats = Clean };

    public IReadOnlyList<UnfoldDisplay> Ready => Dead ? Array.Empty<UnfoldDisplay>() : _made;
    public bool Up { get; private set; }
    public event Action<string>? Gone;
    public event Action? Back, DisplaysChanged;

    public Task SyncAsync()
    {
        Syncs++;
        bool was = Dead; Dead = false;
        _made = Displays.ToList();
        if (was) Back?.Invoke();
        return Task.CompletedTask;
    }

    public Task<string?> ShowAsync() { Shows++; Up = true; return Task.FromResult(OnTop); }
    public void Hide() { Hides++; if (!Hung) Up = false; }
    public void Vanish() { Vanishes++; Up = Up && Stubborn-- > 0; }
    public void Close() { Closes++; _made = new(); if (!Hung) Up = false; }

    public Task<UnfoldAnswer> SendAsync(UnfoldDisplay d, UnfoldOrder o)
    {
        Orders.Add(new(d.Id, o.Op, o.Reduced, o.Picture, o.Picture is { } p ? p.Bgra[0] : -1, Up));
        if (!Mute.Contains(o.Op)) return Task.FromResult(Say(d, o));
        var tcs = new TaskCompletionSource<UnfoldAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting.Add((o.Op, tcs));
        return tcs.Task;
    }

    /// The muted order is answered after all.
    public void Answer(UnfoldOp op, UnfoldAnswer? a = null) { foreach (var w in _waiting.Where(w => w.Op == op).ToArray()) w.Tcs.TrySetResult(a ?? UnfoldAnswer.Done); }
    public void Die(string why) { Dead = true; Gone?.Invoke(why); }
    public void Change(params UnfoldDisplay[] now) { Displays = now.ToList(); DisplaysChanged?.Invoke(); }

    public string Ops(string display = "1") => string.Join(",", Orders.Where(o => o.Display == display).Select(o => o.Op));
    public Told Last(UnfoldOp op) => Orders.Last(o => o.Op == op);
}

/// <summary>Reads the made-up pictures below: "192x108 grey 90", one flat colour.</summary>
sealed class FakeReader : IPictureReader
{
    public List<ScreenPicture> Made { get; } = new();

    public static string Url(int w, int h, int grey) => "data:image/png;base64," + Convert.ToBase64String(Encoding.ASCII.GetBytes($"{w} {h} {grey}"));

    public Task<ScreenPicture?> ReadAsync(string dataUrl)
    {
        var p = Encoding.ASCII.GetString(ScreenCamera.Bytes(dataUrl)!).Split(' ').Select(int.Parse).ToArray();
        var px = new byte[p[0] * p[1] * 4];
        Array.Fill(px, (byte)p[2]);
        var made = new ScreenPicture(p[0], p[1], px);
        Made.Add(made);
        return Task.FromResult<ScreenPicture?>(made);
    }
}

/// <summary>One unfold on the feature host's rig, with a made-up sidecar, clock, lock state and windows.</summary>
sealed class Lab
{
    public readonly Rig R;
    public readonly FakeWindows W = new();
    public readonly FakeReader Reader = new();
    public readonly SessionSignals Session = new();
    public readonly ScreenCover Cover = new();
    public bool? Locked;
    public long? SinceInput = 1_000_000;
    public bool Reduced;
    public ProcessPriorityClass Priority = ProcessPriorityClass.Normal;
    public readonly List<ProcessPriorityClass> Priorities = new();

    Lab(ManualTime time, bool test) => R = new Rig(time, test);

    public static void Run(Func<Lab, Task> body, bool test = true, Action<Lab>? before = null) => HostLoop.Run(async (_, time) =>
    {
        var l = new Lab(time, test);
        l.R.Platform.Start();
        l.R.Platform.Answer("hotkey", "{\"ok\":true}");
        l.R.Platform.Answer("unfold.watch", "{\"watching\":true,\"display\":\"on\",\"lid\":\"open\",\"registered\":3,\"reason\":null}");
        l.R.Platform.Answer("unfold.input", "{\"on\":true}");
        l.R.Platform.Handle("backdrop", a => Picture(a));
        before?.Invoke(l);
        l.R.Host.Load(new[] { FeatureDescriptor.Of(typeof(UnfoldFeature).GetCustomAttribute<FeatureAttribute>()!, () => new UnfoldFeature(new UnfoldFeature.Host(
            l.W, l.Reader, new HostClock(time), l.Session, () => l.Locked, () => l.SinceInput, () => l.Reduced,
            new PlayPriority(ProcessPriorityClass.AboveNormal, () => l.Priority, p => { l.Priority = p; l.Priorities.Add(p); }), l.Cover)), UnfoldFeature.Options) });
        await l.R.Host.Installed;
        await l.Settle();
        await body(l);
        // Whatever a test did, nothing may be left over the screen a little later.
        l.W.Hung = false;
        await l.R.Host.StopAllAsync("test over");
        await l.Pass(3000);
        Assert.False(l.W.Up);
    });

    public static PlatformReply Ok(string json) => PlatformReply.Success(JsonDocument.Parse(json).RootElement.Clone());
    public static PlatformReply Picture(JsonElement a, int grey = 120, int? h = null) =>
        Ok($"{{\"png\":\"{FakeReader.Url(a.GetProperty("w").GetInt32(), h ?? a.GetProperty("h").GetInt32(), grey)}\"}}");

    public async Task Settle() { for (int i = 0; i < 12; i++) { await Task.Yield(); R.Time.AdvanceMs(1); } }
    public async Task Pass(double ms) { await Settle(); R.Time.AdvanceMs(ms); await Settle(); }

    public async Task Lock() { Session.Raise(true); await Settle(); }
    public async Task Unlock() { Session.Raise(false); await Settle(); }
    public async Task Say(string json) { R.Platform.Raise("unfold", json); await Settle(); }
    public Task Display(string state) => Say($"{{\"what\":\"display\",\"state\":\"{state}\"}}");
    /// Input as the sidecar tells it, for the watch that runs now (or an old one).
    public Task Input(int? token = null) => Say($"{{\"what\":\"input\",\"token\":{token ?? Token},\"afterMs\":5}}");

    public List<JsonElement> Calls(string verb) => R.Platform.Calls.Where(c => c.Verb == verb).Select(c => JsonDocument.Parse(c.ArgsJson).RootElement.Clone()).ToList();
    /// The watch that runs now: 0 = none.
    public int Token => Calls("unfold.input") is { Count: > 0 } c && c[^1].GetProperty("on").GetBoolean() ? c[^1].GetProperty("token").GetInt32() : 0;
    public int Poll => Calls("unfold.input").Last(c => c.GetProperty("on").GetBoolean()).GetProperty("pollMs").GetInt32();
    public List<string> Lines(string part) => R.Lines.Where(l => l.Contains(part, StringComparison.Ordinal)).ToList();

    public async Task<JsonElement> Status() => (await R.Bus.CallAsync("unfold.status")).Result;
    public async Task<string> Phase() => (await Status()).GetProperty("phase").GetString()!;
    public async Task<int> Count(string what) => (await Status()).GetProperty(what).GetInt32();
    public async Task<string?> LastSkip() => (await Status()).GetProperty("last") is { ValueKind: JsonValueKind.Object } l ? l.GetProperty("skipped").GetString() : null;
}

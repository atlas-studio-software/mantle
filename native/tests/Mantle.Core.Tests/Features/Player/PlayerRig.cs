using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Features;
using Mantle.Core.Features.Player;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests;

/// <summary>A player window that exists only in the test.</summary>
public sealed class FakeShell : IPlayerShell
{
    public readonly List<string> Shown = [], Closed = [], Ops = [];
    public readonly List<PlayerLoad> Loads = [];
    public string? ShowFails;
    public int Changed;
    public Func<Task>? OnClose;
    public string? Show(string via) { if (ShowFails is null) Shown.Add(via); return ShowFails; }
    public Task CloseAsync(string why) { Closed.Add(why); return OnClose?.Invoke() ?? Task.CompletedTask; }
    public void Load(PlayerLoad load) => Loads.Add(load);
    public void LibraryChanged() => Changed++;
    public string? Do(string op) { Ops.Add(op); return op == "full" ? "it would not" : null; }
}

/// <summary>[Feature("player")] on the feature host's test rig. Its folders are the ones the test made.</summary>
public sealed class PlayerRig : IAsyncDisposable
{
    public Rig R = null!;
    public FakeShell? Shell;
    public MemoryStore Store => R.Stores.Get(@"features\player.json");
    public PlayerFeature F => PlayerFeature.Current!;

    public static void Play(Func<PlayerRig, Task> body, bool test = false, bool window = true, Action<PlayerRig>? before = null, Func<PlayerFeature.Host, PlayerFeature.Host>? host = null) => HostLoop.Run(async (_, time) =>
    {
        await using var k = await Beside(time, window ? new FakeShell() : null, test, before, host);
        await body(k);
    });

    public static async Task<PlayerRig> Beside(ManualTime time, FakeShell? shell, bool test = false, Action<PlayerRig>? before = null, Func<PlayerFeature.Host, PlayerFeature.Host>? host = null)
    {
        PlayerFeature.ResetModule();
        var k = new PlayerRig { R = new Rig(time, test: test), Shell = shell };
        before?.Invoke(k);
        k.R.Platform.Start();
        var h = new PlayerFeature.Host(Shell: shell, Clock: new HostClock(time));
        h = host?.Invoke(h) ?? h;
        k.R.Host.Load(new[] { FeatureDescriptor.Of(typeof(PlayerFeature).GetCustomAttribute<FeatureAttribute>()!, () => new PlayerFeature(h), PlayerFeature.Options) });
        await k.R.Host.Installed;
        await k.R.Host.ApplyLiveAsync();
        return k;
    }
    public ValueTask DisposeAsync() { PlayerFeature.ResetModule(); return ValueTask.CompletedTask; }

    public async Task<CommandResult> Call(string verb, string args = "{}") => await R.Bus.CallAsync("player." + verb, (JsonObject)JsonNode.Parse(args)!);
    public async Task<JsonElement> Ok(string verb, string args = "{}") { var r = await Call(verb, args); Assert.True(r.Ok, verb + ": " + r.Error); return r.Result; }
    public async Task<string?> No(string verb, string args = "{}") { var r = await Call(verb, args); Assert.False(r.Ok, verb); return r.Error; }
    public static string J(params (string Key, object? Value)[] o) => JsonSerializer.Serialize(o.ToDictionary(x => x.Key, x => x.Value));
}

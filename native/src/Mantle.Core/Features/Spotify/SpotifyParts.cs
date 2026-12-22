using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.Core.Features.GameMode;

namespace Mantle.Core.Features.Spotify;

/// <summary>What the card shows about Spotify's processes: how many, their memory in MB (null: unknown), their visible windows.</summary>
public sealed record SpotifySnapshot(int Count, double? WsMb, double? PrivateWsMb, double? PrivateMb, int Visible);

/// <summary>
/// Everything Mantle asks Windows about Spotify.exe or does to it, injected: a test never starts, closes or trims a real
/// program. A read that fails throws, so "unknown" is never mistaken for "not running".
/// </summary>
public interface ISpotifyProc
{
    bool Exists(string exe);
    Task<IReadOnlyList<int>> Running();
    Task<IReadOnlyList<SpotifyProc>> List();
    Task<SpotifyMem> Mem(int root, string? created);
    Task<SpotifyTrimmed> TrimTree(int root, string? created, IReadOnlyList<int> skip);
    Task<SpotifyAudio> Audio();
    /// Whether any Spotify window shows.
    Task<bool> Visible();
    Task<SpotifySnapshot> Snapshot();
    Task<IReadOnlyList<GameProc>> Games();
    /// The new process id, or 0 and why it did not start.
    Task<(int Pid, string? Reason)> Launch(string exe, IReadOnlyList<string> args);
    /// Ask one tree to close. Null when asked, else what went wrong.
    Task<string?> ClosePid(int pid);
    /// Force one tree closed. Null when done, else what went wrong.
    Task<string?> KillPid(int pid);
}

/// <summary>Every wait of the service, in ms (_spotify-app.js DEFAULTS).</summary>
public sealed record SpotifyTimes
{
    public double Eval { get; init; } = 6000;
    public double Search { get; init; } = 9000;
    public double StartWait { get; init; } = 30_000;
    public double Poll { get; init; } = 700;
    public double CloseWait { get; init; } = 8000;
    public double VerifyDelay { get; init; } = 650;
    public double StepDelay { get; init; } = 350;
    public double HideVerify { get; init; } = 900;
    public double PlayVerify { get; init; } = 2500;
    public double WindowVerify { get; init; } = 700;
    public double LoadWait { get; init; } = 180_000;
    public double LoadPoll { get; init; } = 2000;
    public double ForceAfter { get; init; } = 5000;
    public double ForceWait { get; init; } = 5000;
    public double HideEval { get; init; } = 10_000;
    public double HideEvalMax { get; init; } = 30_000;
    public IReadOnlyList<double> HideRetry { get; init; } = new double[] { 2000, 5000, 15_000, 30_000 };
    public double HideRetryEvery { get; init; } = 60_000;
    public int HideRetryMax { get; init; } = 12;
    public double RehideSettle { get; init; } = 60_000;
    public double ArtRetry { get; init; } = 60_000;
    public double LikeWait { get; init; } = 3000;
    public double LikeSettle { get; init; } = 300;
    public double IdleCheck { get; init; } = 60_000;
    public double Ping { get; init; } = 1500;
}

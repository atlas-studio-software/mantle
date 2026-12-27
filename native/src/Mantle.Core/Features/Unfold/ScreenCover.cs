using System;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Unfold;

/// <summary>What a cover or a reveal came to. Not covered = <see cref="Reason"/> in plain words, never a throw.</summary>
/// <param name="Already">It was so before the ask.</param>
/// <param name="Partial">Covered, but not on every display.</param>
/// <param name="Note">Done, with something to know.</param>
public sealed record CoverAnswer(bool Ok, string? Reason = null, bool Already = false, string? Partial = null, string? Note = null)
{
    public static CoverAnswer No(string why) => new(false, why);
}

/// <param name="By">Who covered it, or null.</param>
/// <param name="Reason">Why it is not available.</param>
public sealed record CoverState(bool Available, bool Covered, string? By = null, string? Reason = null);

/// <summary>Who draws the cover (the Unfold feature).</summary>
public interface ICoverProvider
{
    Task<CoverAnswer> CoverAsync(string? from);
    Task<CoverAnswer> RevealAsync(string? from);
    bool Covered { get; }
    string? By { get; }
}

/// <summary>
/// The blurred full-screen cover any feature can ask for (lib/features/_unfold-bus.js): the live screen folds into blur,
/// and unfolds back on <see cref="RevealAsync"/>, on any key or mouse input, after 15 minutes, when the screen locks, or
/// when its asker is gone. Host thread.
/// </summary>
/// <example><code>
/// var a = await ScreenCover.Shared.CoverAsync("lookaway", ctx.Stopping);   // resolves when the screen sits blurred
/// if (!a.Ok) say(a.Reason);
/// ScreenCover.Shared.Changed += s => { if (!s.Covered) TheUserIsBack(); };  // however it was revealed
/// </code></example>
public sealed class ScreenCover
{
    public const string None = "the screen cover is not running (the Unfold feature is down or resting)";
    /// The App's one screen cover; a test brings its own.
    public static readonly ScreenCover Shared = new();

    ICoverProvider? _provider;
    CancellationTokenRegistration _holder;
    CoverState _said = new(false, false, null, None);

    public CoverState State => _provider is { } p ? new(true, p.Covered, p.Covered ? p.By : null) : new(false, false, null, None);

    /// Every covered or uncovered, available or not, whoever caused it.
    public event Action<CoverState>? Changed;

    public IDisposable Provide(ICoverProvider provider)
    {
        _provider = provider;
        Notify();
        return new Gone(() => { if (ReferenceEquals(_provider, provider)) { _provider = null; Notify(); } });
    }

    /// <summary>Resolves when the screen sits blurred, or with the reason it does not.</summary>
    /// <param name="from">The asker's short name ("lookaway").</param>
    /// <param name="holder">The first asker's life (its <c>ctx.Stopping</c>): once cancelled, the screen is revealed, so a stopped or
    /// crashed feature never leaves it blurred.</param>
    public async Task<CoverAnswer> CoverAsync(string? from, CancellationToken holder = default)
    {
        if (_provider is not { } p) return CoverAnswer.No(None);
        if (holder.IsCancellationRequested) return CoverAnswer.No("whoever asked for the screen cover has stopped");
        if (holder.CanBeCanceled && !p.Covered)
        {
            _holder.Dispose();
            var home = SynchronizationContext.Current;
            _holder = holder.Register(() =>
            {
                void Reveal(object? _) => _ = RevealAsync(from);
                if (home == null || SynchronizationContext.Current == home) Reveal(null); else home.Post(Reveal, null);
            });
        }
        CoverAnswer a;
        try { a = await p.CoverAsync(from).ConfigureAwait(true); }
        catch (Exception e) { a = CoverAnswer.No($"the screen cover failed: {Platform.PlatformWords.Why(e)}"); }
        if (!p.Covered) { _holder.Dispose(); _holder = default; }   // nothing of this ask is left to end
        return a;
    }

    public async Task<CoverAnswer> RevealAsync(string? from)
    {
        if (_provider is not { } p) return CoverAnswer.No(None);
        try { return await p.RevealAsync(from).ConfigureAwait(true); }
        catch (Exception e) { return CoverAnswer.No($"the screen reveal failed: {Platform.PlatformWords.Why(e)}"); }
    }

    /// The provider calls this on every covered or uncovered.
    public void Notify()
    {
        var now = State;
        if (!now.Covered) { _holder.Dispose(); _holder = default; }
        if (now == _said) return;
        _said = now;
        foreach (var f in Changed?.GetInvocationList() ?? Array.Empty<Delegate>())
            try { ((Action<CoverState>)f)(now); } catch (Exception) { /* an asker's bug must not break the cover */ }
    }

    sealed class Gone : IDisposable
    {
        Action? _then;
        public Gone(Action then) => _then = then;
        public void Dispose() { var f = _then; _then = null; f?.Invoke(); }
    }
}

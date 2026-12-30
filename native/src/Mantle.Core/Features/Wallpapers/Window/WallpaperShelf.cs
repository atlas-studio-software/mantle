using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Wallpapers.Window;

/// <summary>Everything the window shows of the library, read in one go.</summary>
public sealed record WallpaperListing
{
    /// False = the library has not been read yet: the window waits.
    public bool Loaded { get; init; } = true;
    public string LoadError { get; init; } = "";
    public string SaveError { get; init; } = "";
    public IReadOnlyList<WallpaperCard> Own { get; init; } = Array.Empty<WallpaperCard>();
    public IReadOnlyList<WallpaperCard> BuiltIn { get; init; } = Array.Empty<WallpaperCard>();
    /// What is picked for the desktop; a built-in photo that is gone still has a card here. Null = nothing picked.
    public WallpaperCard? Current { get; init; }
    public bool BuiltInOk { get; init; } = true;
    public string BuiltInReason { get; init; } = "";
    public string BuiltInNote { get; init; } = "";
    public IReadOnlyList<string> Categories { get; init; } = Array.Empty<string>();
    public required WallpaperState State { get; init; }
    public bool UserPaused { get; init; }
    public (int Done, int Total)? Importing { get; init; }
    public LivelyReport? Report { get; init; }
    public bool LivelyInstalled { get; init; }
    public IReadOnlyList<WallpaperRuleLine> Rules { get; init; } = Array.Empty<WallpaperRuleLine>();
    public bool RulesFromLively { get; init; }
    /// Why Lively's settings could not be read, "" when they could.
    public string LivelySettings { get; init; } = "";
    public string Dir { get; init; } = "";
    public bool Test { get; init; }
}

/// <summary>What the window needs of the wallpaper library, and nothing more. Every call may touch the disk, so the model makes them off the UI thread.</summary>
public interface IWallpaperShelf
{
    /// Something changed; read again. Comes on any thread.
    event Action? Changed;
    WallpaperListing Read();
    WallpaperAnswer Set(string id);
    WallpaperAnswer Shuffle(string? category);
    (string? Url, string Reason) CreditPage(string id);
    IReadOnlyList<WallpaperAdded> Add(IReadOnlyList<string?> paths);
    WallpaperAnswer Remove(string id);
    WallpaperAnswer Undo(string id);
    LivelyReport Import(bool force);
    WallpaperAnswer SetPaused(bool paused);
    (WallpaperPropSet? Set, IReadOnlyDictionary<string, IReadOnlyList<string>> Options, string Reason) Props(string id);
    WallpaperAnswer SetProp(string id, string name, JsonNode? value, bool save);
    WallpaperAnswer ResetProps(string id);
    /// The file of a video that needs a picture, or null when it cannot be drawn now.
    string? VideoFile(string id);
    WallpaperAnswer SetThumb(string id, byte[] jpeg);
    WallpaperAnswer ThumbFailed(string id, string why);
}

/// <summary>The real library behind the window.</summary>
/// <param name="videoOnGraphicsCard">Whether this PC decodes video on its graphics card: true, false, or null when it cannot be told. For tests; normally <see cref="VideoOnCard"/></param>
public sealed class LibraryShelf(Wallpapers walls, bool test, Func<bool?>? videoOnGraphicsCard = null) : IWallpaperShelf
{
    public event Action? Changed { add => walls.LibraryChanged += value; remove => walls.LibraryChanged -= value; }

    public WallpaperListing Read()
    {
        var rules = walls.Pause.Rules;
        return new() {
            Loaded = walls.Library.Loaded, LoadError = walls.Library.LoadError, SaveError = walls.Library.SaveError,
            Own = walls.Cards(), BuiltIn = walls.PresetCards(), Current = walls.CurrentCard(),
            BuiltInOk = walls.Presets.Ok, BuiltInReason = walls.Presets.Reason, BuiltInNote = walls.Presets.Note, Categories = walls.Presets.Categories,
            State = walls.State(), UserPaused = walls.Library.UserPaused, Importing = walls.Importing,
            Report = LivelyLibrary.LastReport(walls.Library), LivelyInstalled = walls.Lively.Installed,
            Rules = WallpaperPause.Lines(rules, (videoOnGraphicsCard ?? VideoOnCard.Answer)()), RulesFromLively = rules.FromLively, LivelySettings = walls.Lively.SettingsReason,
            Dir = walls.Library.Dir, Test = test,
        };
    }

    public WallpaperAnswer Set(string id) => walls.Set(id);
    public WallpaperAnswer Shuffle(string? category) => walls.Shuffle(category);
    public (string? Url, string Reason) CreditPage(string id) => walls.CreditPage(id);
    public IReadOnlyList<WallpaperAdded> Add(IReadOnlyList<string?> paths) => walls.Add(paths);
    public WallpaperAnswer Remove(string id) => walls.Remove(id);
    public WallpaperAnswer Undo(string id) => walls.Undo(id);
    public LivelyReport Import(bool force) => walls.Import(force);
    public WallpaperAnswer SetPaused(bool paused) => walls.SetPaused(paused);
    public (WallpaperPropSet? Set, IReadOnlyDictionary<string, IReadOnlyList<string>> Options, string Reason) Props(string id) => walls.Props(id);
    public WallpaperAnswer SetProp(string id, string name, JsonNode? value, bool save) => walls.SetProp(id, name, value, save);
    public WallpaperAnswer ResetProps(string id) => walls.ResetProps(id);
    public string? VideoFile(string id) => walls.Library.Get(id) is { } i && walls.Library.Health(i).Ok ? walls.Library.EntryPath(i) : null;
    public WallpaperAnswer SetThumb(string id, byte[] jpeg) => walls.SetThumb(id, jpeg);
    public WallpaperAnswer ThumbFailed(string id, string why) => walls.ThumbFailed(id, why);
}

/// <summary>Where the model's work runs. <paramref name="Quick"/> and <paramref name="Slow"/> each run their jobs one at a time, in order.</summary>
/// <param name="Quick">Reads, picks, settings, removals</param>
/// <param name="Slow">Adding and importing, which can take minutes</param>
/// <param name="Ui">Back to the UI thread</param>
/// <param name="Later">Once, on the UI thread, after this long</param>
public sealed record WallpaperLanes(Action<Action> Quick, Action<Action> Slow, Action<Action> Ui, Action<TimeSpan, Action> Later)
{
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;
    public Action<string>? Log { get; init; }

    /// <summary>The real ones: two queues on the thread pool.</summary>
    public static WallpaperLanes Real(Action<Action> ui, Action<TimeSpan, Action> later, Action<string>? log = null)
        => new(new OneAtATime().Run, new OneAtATime().Run, ui, later) { Log = log };

    internal sealed class OneAtATime
    {
        readonly object _lock = new();
        Task _last = Task.CompletedTask;

        public void Run(Action job)
        {
            lock (_lock) _last = _last.ContinueWith(_ => job(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }
}

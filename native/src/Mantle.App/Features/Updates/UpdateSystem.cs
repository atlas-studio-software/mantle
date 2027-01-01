using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Features.Unfold;
using Mantle.Core.Boot;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Features.Clips;
using Mantle.Core.Features.Files;
using Mantle.Core.Features.LookAway;
using Mantle.Core.Features.Notes;
using Mantle.Core.Features.Updates;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;

namespace Mantle.App.Features.Updates;

/// <summary>
/// What only the app knows, for Mantle to install its own updates (<see cref="UpdateParts"/>): where it runs, what is going on
/// at the PC, how to start the installer, and whether this Mantle is really up. A --test run starts no installer (it writes down
/// what it would have started) and asks Windows nothing about the person at the PC but whether something is full screen.
/// </summary>
internal sealed class UpdateSystem
{
    /// <summary>What the app lends.</summary>
    /// <param name="Ending">Mantle is on its way out.</param>
    /// <param name="SessionEnding">Windows is shutting down, restarting or signing out.</param>
    /// <param name="Resting">Why Mantle rests, or which game runs; null: neither.</param>
    /// <param name="Media">The last look at what plays, or null while there was none.</param>
    internal sealed record Lent(string DataRoot, SafeFile Files, Stores Stores, IPlatform Platform, EventHub Events,
        Func<bool> Ending, Func<bool> SessionEnding, Func<string?> Resting, Func<JsonObject?> Media, Action<string> Log);

    /// A test run's idle time: nobody is at the PC (pretend).
    const double PretendIdle = 60 * 60;
    static readonly TimeSpan QuietLimit = TimeSpan.FromSeconds(2);

    readonly bool _test;
    readonly string _folder;
    readonly Lent _app;
    readonly FactReader _facts;
    readonly ControllerUse _pads = new(UpdateWindows.Pads, TimeProvider.System);
    readonly long _started = Stopwatch.GetTimestamp();

    UpdateSystem(string folder, bool test, Lent app)
    {
        _folder = folder; _test = test; _app = app;
        _facts = new FactReader(l => app.Log("updates: " + l));
        Life = new LifeSign(TimeProvider.System, takesOver: !test, app.Ending, l => app.Log("updates: " + l));
    }

    /// Null for a copy that may not install updates.
    public static UpdateSystem? Make(bool live, bool test, string? hook, Lent app)
        => UpdatePlace.Folder(AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            Host.Installed, live, test, hook, app.DataRoot) is { } folder ? new UpdateSystem(folder, test, app) : null;

    public UpdateParts Parts => new(new UpdateFolder(_folder), Moment, Finish, Start, Life.Up);

    /// Hears from the app what makes this Mantle "up".
    public LifeSign Life { get; }

    /// Host thread. What Windows may answer slowly comes first, all at once and off this thread; Mantle's own state and the last
    /// input come last, so that they are as new as the answer.
    async Task<UpdateMoment> Moment()
    {
        var pads = Ask<double?>("a controller", _pads.SinceAsync);
        var session = Ask("the lock screen", UnfoldSystem.Session);
        var camera = Ask("the camera", () => CameraUse.Read().InUse);
        var microphone = Ask("the microphone", () => CameraUse.ReadMicrophone().InUse);
        var battery = Ask("the battery", UpdateWindows.Battery);
        var metered = Ask("a metered connection", UpdateWindows.Metered);
        var smart = Ask("Smart App Control", UpdateWindows.SmartControl);
        await Task.WhenAll(pads, session, camera, microphone, battery, metered, smart).ConfigureAwait(true);
        bool? full = await _facts.HereAsync<bool?>("full screen", async () =>
            MomentFacts.FullScreen(await _app.Platform.CallAsync("toasts.quiet", new JsonObject(), QuietLimit).ConfigureAwait(true))).ConfigureAwait(true);

        return new UpdateMoment
        {
            IdleSeconds = _test ? PretendIdle : _facts.Here<double?>("the last input", () => UnfoldSystem.SinceInputMs() / 1000.0),
            ControllerSeconds = pads.Result,
            FullScreen = full,
            Resting = _facts.Here<bool?>("a running game", () => _app.Resting() != null),
            Away = MomentFacts.Away(session.Result.Locked, session.Result.InFront, UpdateWindows.ScreenOn),
            Recording = _facts.Here<bool?>("a recording", () => MomentFacts.Any(MomentFacts.ScreenRecording(_app.Events), ClipsFeature.Recording)),
            Camera = camera.Result,
            Microphone = microphone.Result,
            Sound = _facts.Here<bool?>("sound", () => MomentFacts.Sound(_app.Media())),
            TimerSeconds = _facts.Here<double?>("timers", () => MomentFacts.TimerSeconds(_app.Events, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())),
            HalfDone = _facts.Here<string?>("half-done work", () => MomentFacts.HalfDone(NotesFeature.Unsaved, FilesFeature.Working)),
            OnBattery = battery.Result.On,
            BatteryPercent = battery.Result.Percent,
            Metered = metered.Result,
            UpSeconds = _test ? null : Stopwatch.GetElapsedTime(_started).TotalSeconds,
            Ending = _facts.Here<bool?>("the end of the session", () => _app.SessionEnding() || _app.Ending()),
            SmartControl = smart.Result,
        };
    }

    /// Every question to Windows about this PC goes through here: a test run asks none of them.
    Task<T> Ask<T>(string what, Func<T> read) => _test ? Task.FromResult<T>(default!) : _facts.Aside(what, read);
    Task<T> Ask<T>(string what, Func<Task<T>> read) => _test ? Task.FromResult<T>(default!) : _facts.Aside(what, read);

    /// Host thread. The notes save through their own gate, as when the pad loses the keyboard; the stores end what they are writing.
    Task Finish()
    {
        NotesFeature.Current?.SaveNow();
        return _app.Stores.WrittenAsync();
    }

    Task<string?> Start(string file, string arguments, string folder)
        => Task.Run(() => _test ? WriteDown(file, arguments, folder) : DetachedStart.Start(file, arguments, folder, l => _app.Log("updates: " + l)));

    /// A test run starts nothing.
    string? WriteDown(string file, string arguments, string folder)
    {
        string path = Path.Combine(_app.DataRoot, PretendStart.FileName);
        return _app.Files.WriteAtomic(path, Encoding.UTF8.GetBytes(PretendStart.Text(file, arguments, folder)), path + ".tmp") is null
            ? null : "the test run could not write down what it would have started";
    }
}

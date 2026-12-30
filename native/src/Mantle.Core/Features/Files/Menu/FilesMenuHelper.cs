// FilesMenuHelper.cs - the life of the menu helper (FILES-202, FILES-203): one process for one opened "More", started
// when it is asked for and gone when nobody needs it. Everything here runs on the host thread; the process itself is
// behind IMenuChild, so slow, silent, crashed and hostile helpers are all played by a fake in the tests.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Files.Menu;

/// <summary>One started helper. Its two callbacks may come on any thread, the lines in order and then the end, once.</summary>
public interface IMenuChild
{
    void Send(string line);
    /// Nothing more will be asked: it ends by itself once no box it shows is open.
    void Goodbye();
    /// Ends it now, whatever it is doing. Never throws, never waits.
    void Kill();
}

/// <summary>Starts a helper; throws when Windows refuses. <c>end</c> says how it ended: "ended", "too much".</summary>
public delegate Task<IMenuChild> MenuStart(Action<string> line, Action<string> end);

public sealed class FilesMenuHelper
{
    readonly HostClock _clock;
    readonly MenuStart _start;
    readonly Func<bool> _admin;
    readonly Action<string> _log;
    readonly List<Live> _live = new();
    int _next;
    bool _stopped;

    public FilesMenuHelper(HostClock clock, MenuStart start, Func<bool> admin, Action<string> log) { _clock = clock; _start = start; _admin = admin; _log = log; }

    sealed class Live
    {
        public IMenuChild? Child;
        public string Token = "";
        public HashSet<int> Can = new();
        public bool Running, Box, Answered, Over;
        public long At;
        public IDisposable? Limit;
        public TaskCompletionSource<MenuAnswer>? Wait;
    }

    /// Helpers that have been started and not ended.
    public int Count => _live.Count;

    /// <summary>The commands for these items and the token to run one with, or why there are none.</summary>
    public async Task<(string Token, IReadOnlyList<MenuCommand> Commands, string? Why)> ListAsync(IReadOnlyList<string> paths)
    {
        static (string, IReadOnlyList<MenuCommand>, string?) No(string why) => ("", Array.Empty<MenuCommand>(), why);
        if (_stopped) return No(FilesMenu.Stopped);
        if (_admin()) return No(FilesMenu.AsAdmin);
        string? folder = null;
        foreach (string p in paths)
        {
            string up = System.IO.Path.GetDirectoryName(p.Length > 3 ? p.TrimEnd('\\') : p) ?? "";
            folder ??= up;
            if (!folder.Equals(up, StringComparison.OrdinalIgnoreCase)) return No(FilesMenu.OneFolder);
        }
        string ask = FilesMenu.AskMenu(paths);
        if (System.Text.Encoding.UTF8.GetByteCount(ask) > FilesMenu.MaxQuestion) return No(FilesMenu.TooLong);
        // one menu is open at a time: the one before it, if none of its commands is running, is over
        foreach (var o in _live.ToArray()) if (!o.Running) End(o, "another menu opened", FilesMenu.Stale);

        var l = new Live { At = _clock.NowMs, Wait = Waiter() };
        var wait = l.Wait.Task;
        _live.Add(l);
        // the clock runs from before the start: a start that hangs is a late answer too
        l.Limit = _clock.Later(FilesMenu.ListLimit, () => End(l, "no list in time", FilesMenu.Late));
        _ = StartAsync(l, ask);
        var a = await wait.ConfigureAwait(true);
        if (a.Kind != "menu") return No(a.Why);
        l.Limit?.Dispose();
        var shown = FilesMenu.Shown(a.Commands!);
        _log($"menu helper: {shown.Count} rows in {_clock.NowMs - l.At} ms");
        if (shown.Count == 0) { Leave(l); return ("", shown, null); }
        if (l.Over) return No(FilesMenu.Crashed);       // it ended right after it answered
        l.Token = "m" + ++_next;
        l.Can = FilesMenu.Runnable(shown);
        l.At = _clock.NowMs;
        l.Limit = _clock.Later(FilesMenu.Life, () => Leave(l));
        return (l.Token, shown, null);
    }

    async Task StartAsync(Live l, string ask)
    {
        try
        {
            var c = await _start(s => _clock.Post(() => Line(l, s)), how => _clock.Post(() => Ended(l, how))).ConfigureAwait(true);
            if (l.Over) { c.Kill(); return; }           // too late, or Mantle Files stopped meanwhile
            l.Child = c;
            c.Send(ask);
        }
        catch (Exception x) when (x is not OutOfMemoryException) { End(l, "did not start: " + Platform.PlatformWords.Kind(x), FilesMenu.NoStart); }
    }

    /// <summary>Runs one listed command. Null when it ran, else why not. Answers when the command is done: with a box of
    /// the other program open, that is when the person has closed it.</summary>
    public async Task<string?> RunAsync(string token, int cmd, long near)
    {
        if (_stopped) return FilesMenu.Stopped;
        if (_admin()) return FilesMenu.AsAdmin;
        if (Find(token, cmd) is not { } l) return FilesMenu.Stale;
        int busy = 0;
        foreach (var o in _live) if (o.Running) busy++;
        if (busy >= FilesMenu.MaxBusy) return FilesMenu.Busy;
        l.Running = true;
        l.At = _clock.NowMs;
        l.Wait = Waiter();
        var wait = l.Wait.Task;
        l.Limit?.Dispose();
        l.Limit = _clock.Later(FilesMenu.RunLimit, () => End(l, "no answer in time", FilesMenu.RunLate));
        l.Child.Send(FilesMenu.AskRun(cmd, near));
        var a = await wait.ConfigureAwait(true);
        _log($"menu helper: a command {(a.Kind == "done" ? "ran" : "did not run")}, {_clock.NowMs - l.At} ms");
        return a.Kind == "done" ? null : a.Why;
    }

    /// The open menu that listed this command, or null: it is over, too old, already running one, or never listed it.
    Live? Find(string token, int cmd) => _live.Find(x => x.Token.Length > 0 && x.Token == token) is { Running: false, Child: not null } l
        && _clock.NowMs - l.At <= FilesMenu.Life.TotalMilliseconds && l.Can.Contains(cmd) ? l : null;
    /// Running this one would not be refused as stale.
    public bool Has(string token, int cmd) => Find(token, cmd) != null;

    /// The menu was closed without a choice: its helper is not needed any more.
    public void Closed(string token) { if (_live.Find(x => x.Token.Length > 0 && x.Token == token && !x.Running) is { } l) Leave(l); }

    /// Mantle Files stops (a restart, an exit, a switch in the tray): nothing is waited for and nothing stays.
    public void Stop()
    {
        _stopped = true;
        foreach (var l in _live.ToArray()) End(l, "Mantle Files stopped", FilesMenu.Stopped);
    }

    static TaskCompletionSource<MenuAnswer> Waiter() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    void Line(Live l, string line)
    {
        if (l.Over) return;
        var a = FilesMenu.Read(line);
        bool fits = a != null && (a.Kind == "menu" ? !l.Running && l.Wait != null : a.Kind is "no" || l.Running);
        if (!fits) { End(l, "an answer that cannot be used", l.Running ? FilesMenu.RunCrashed : FilesMenu.Unreadable); return; }
        switch (a!.Kind)
        {
            case "box":
                l.Box = a.Open;
                // while a box is open the person sets the pace; without one the command has its time again
                l.Limit?.Dispose();
                l.Limit = a.Open ? null : After(l);
                break;
            case "menu": Answer(l, a); break;
            case "done":
                Answer(l, a);
                l.Answered = true;
                l.Child!.Goodbye();
                if (!l.Box) { l.Limit?.Dispose(); l.Limit = After(l); }
                break;
            case "no":
                if (l.Wait == null) { End(l, "an answer nobody asked for", FilesMenu.Unreadable); return; }
                Answer(l, a with { Why = l.Running
                    ? a.Why == "stale" ? FilesMenu.Stale : FilesMenu.RunRefused
                    : a.Why switch { "missing" => FilesMenu.Missing, "folder" => FilesMenu.OneFolder, _ => FilesMenu.NoMenu } });
                Leave(l);
                break;
        }
    }

    IDisposable After(Live l) => l.Answered
        ? _clock.Later(FilesMenu.AfterLimit, () => End(l, "still there with nothing open", ""))
        : _clock.Later(FilesMenu.RunLimit, () => End(l, "no answer in time", FilesMenu.RunLate));

    static void Answer(Live l, MenuAnswer a) { var w = l.Wait; l.Wait = null; w?.TrySetResult(a); }

    /// It ended by itself. In the middle of a question that is a crash, whatever its exit code was.
    void Ended(Live l, string how)
    {
        if (l.Over) return;
        if (l.Wait != null) _log("menu helper: it ended before it answered (" + how + ")");
        Over(l, how == "too much" && !l.Running ? FilesMenu.Unreadable : l.Running ? FilesMenu.RunCrashed : FilesMenu.Crashed);
    }

    /// Nothing more to ask: it goes by itself, and is ended when it does not.
    void Leave(Live l)
    {
        if (l.Over) return;
        l.Token = "";
        l.Child?.Goodbye();
        l.Limit?.Dispose();
        l.Limit = _clock.Later(TimeSpan.FromSeconds(3), () => End(l, "it did not go by itself", ""));
    }

    void End(Live l, string log, string why)
    {
        if (l.Over) return;
        _log("menu helper: ended (" + log + ")");
        l.Child?.Kill();
        Over(l, why);
    }

    void Over(Live l, string why)
    {
        l.Over = true;
        l.Token = "";
        l.Limit?.Dispose();
        _live.Remove(l);
        Answer(l, new("no", why));
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Spotify;

/// <summary>What one call to the host came back with. Ok false: the host could not run it at all, and Error says why.</summary>
public sealed record SpotAnswer(bool Ok, JsonObject? Result, string? Error);

/// <summary>Everything the section draws, top to bottom. An empty string or a null action is not drawn.</summary>
public sealed record SpotView
{
    public bool Show { get; init; }
    public bool Open { get; init; }
    public bool Connected { get; init; }
    public string Hint { get; init; } = "";
    public bool HintBad { get; init; }
    public string HeadTip { get; init; } = "";
    public string Pause { get; init; } = "";
    public string PauseTip { get; init; } = "";
    public bool PauseBad { get; init; }
    public SpotAct? Idle { get; init; }
    public string Note { get; init; } = "";
    public string NoteRaw { get; init; } = "";
    public bool NoteBad { get; init; }
    public string Warn { get; init; } = "";
    public string WarnRaw { get; init; } = "";
    public SpotAct? WarnAct { get; init; }
    public SpotAct? QueueTab { get; init; }
    public SpotAct? LibTab { get; init; }
    public SpotAct? Heart { get; init; }
    public SpotAct? Shuffle { get; init; }
    public SpotAct? Repeat { get; init; }
    public bool RepeatOne { get; init; }
    public IReadOnlyList<SpotItem> Items { get; init; } = Array.Empty<SpotItem>();
    public string Typed { get; init; } = "";
    public string Typing { get; init; } = "";
    public SpotAct? More { get; init; }
    public bool MoreOpen { get; init; }
    public bool MoreFlag { get; init; }
    public string Line { get; init; } = "";
    public string LineTip { get; init; } = "";
    public SpotAct? Window { get; init; }
    public SpotAct? Quit { get; init; }
    public string Problem { get; init; } = "";
    public string ProblemRaw { get; init; } = "";
    public string Fine { get; init; } = "";
    public string Game { get; init; } = "";
    public bool GameBad { get; init; }
    public SpotAct? GameClose { get; init; }
    public SpotAct? GameBack { get; init; }
    public SpotAct? Auto { get; init; }
    public string AutoMore { get; init; } = "";
    public string AutoFail { get; init; } = "";
}

/// <summary>
/// The Spotify section of the now-playing card, without its pixels (ui/bar/spotify.js): what was read, what is being
/// done, what is armed and what was last said. One thread only. It owns no timer: <see cref="Wait"/> says when it wants
/// <see cref="Tick"/> next (null: nothing is due), and it is null whenever the card is shut, so nothing runs at rest.
/// An answer that arrives after the card closed is dropped.
/// </summary>
public sealed class SpotifyCard
{
    public const double Every = 8000, Settle = 700, ArmFor = 5000, NoteFor = 6000, TypeWait = 380;
    public const int QueryMax = 100;
    public const string LikedId = "ctx:liked", LikedName = "Liked Songs";

    readonly Func<string, JsonObject, Task<SpotAnswer>> _call;
    readonly Func<double> _now;
    readonly Action _changed;

    bool _open, _reading, _readAgain, _launching, _infoLoading, _libLoading, _searching, _restartArmed, _quitArmed, _noteBad, _autoBusy;
    int _life, _infoRun, _searchRun;
    JsonObject? _shown, _status, _q, _info, _lib, _results, _auto;
    JsonNode? _win;
    string? _qErr, _libErr, _resultsErr;
    string _track = "", _infoErr = "", _busy = "", _note = "", _noteRaw = "", _typed = "", _query = "", _resultsFor = "", _typing = "", _autoFail = "";
    bool? _liked;
    string? _likeFor;   // the song a like on its way was sent for
    readonly HashSet<string> _added = new(StringComparer.Ordinal);
    readonly Dictionary<string, bool> _pending = new(StringComparer.Ordinal);
    double? _refreshAt, _trackAt, _armUntil, _noteUntil, _searchAt;

    /// <param name="call">A host call by its full name ("spotify.queue"). </param>
    /// <param name="now">Wall-clock ms, the clock every time in Spotify's answers is on.</param>
    /// <param name="changed">Something to draw changed.</param>
    public SpotifyCard(Func<string, JsonObject, Task<SpotAnswer>> call, Func<double> now, Action changed)
    {
        _call = call; _now = now; _changed = changed;
    }

    /// Kept for the session, as the card opens and closes.
    public bool Expanded { get; private set; }
    public bool MoreOpen { get; private set; }
    public string Tab { get; private set; } = "queue";

    public string State => _status == null ? "checking" : SpotifyCardView.Say(_status, "state") is { Length: > 0 } s ? s : "checking";
    public bool Connected => State == "connected";
    bool Live => _open && Expanded && _shown != null;
    /// Spotify's cover for the song shown, when Windows gave none.
    public string? Cover(JsonObject? session) => SpotifyCardView.Cover(session, _q);

    // ---- what comes in
    /// The card opened, on this session (null, or another app's: the section is not drawn).
    public void Open(JsonObject? session)
    {
        _open = true;
        Take(session);
        _track = TrackOf(_shown);
        if (_shown != null) { _ = LoadStatus(); if (Live && Connected) ReadAll(); }
        Arm();
        _changed();
    }

    public void Close()
    {
        _open = false; _life++;
        _reading = _readAgain = _launching = _infoLoading = _libLoading = _searching = _noteBad = _autoBusy = false;
        _q = _info = _lib = _results = null; _qErr = _libErr = _resultsErr = null; _liked = null; _shown = null;
        _infoErr = _busy = _note = _noteRaw = _typed = _query = _resultsFor = _typing = _autoFail = _track = "";
        _added.Clear(); _pending.Clear();
        _refreshAt = _trackAt = _noteUntil = _searchAt = null;
        Disarm();
    }

    /// The media session changed. A new song re-reads the queue and the player once Spotify has settled.
    public void Shown(JsonObject? session)
    {
        if (!_open) return;
        var had = _shown != null;
        Take(session);
        var t = TrackOf(_shown);
        if (_shown != null && !had) { _track = t; _ = LoadStatus(); if (Live && Connected) ReadAll(); }
        else if (t != _track) { _track = t; if (Live) _trackAt = _now() + Settle; }
        Arm();
        _changed();
    }
    void Take(JsonObject? session) => _shown = SpotifyCardView.IsSpotify(session) ? session : null;
    static string TrackOf(JsonObject? s) => s == null ? "" : string.Join('|', SpotifyCardView.Say(s, "aumid"), SpotifyCardView.Say(s, "title"), SpotifyCardView.Say(s, "artist"));

    /// spotify.status, pushed or read.
    public void Status(JsonObject? st)
    {
        if (st == null) return;
        var was = Connected;
        _status = st;
        if (st.ContainsKey("window")) _win = st["window"];
        if (!Connected) { _q = null; _qErr = null; _info = null; _infoErr = ""; _liked = null; _quitArmed = false; }
        if (State != "noport") _restartArmed = false;
        if (!_quitArmed && !_restartArmed) _armUntil = null;
        if (Connected && !was && Live) ReadAll();
        Arm();
        _changed();
    }
    void Status(string state, string reason)
    {
        var st = _status?.DeepClone() as JsonObject ?? new JsonObject();
        st["state"] = state; st["reason"] = reason; st.Remove("window");
        Status(st);
    }

    public void AutoPause(JsonObject? a)
    {
        if (a == null) return;
        _auto = a;
        _changed();
    }

    /// Whether the search box was given the keyboard.
    public void Typing(bool ok, string? why)
    {
        _typing = ok ? "" : "Typing may not reach this box: " + SpotifyCardView.Plain(why, "the bar was not given the keyboard");
        _changed();
    }

    /// spotify.status pushes cannot be heard: the list still reads itself, and says so.
    public void Unheard(string? reason)
    {
        Tell("Live updates from Spotify are off (" + SpotifyCardView.Plain(reason) + "), so this list refreshes every 8 s instead", true, reason);
        _changed();
    }

    /// Esc undoes the nearest thing first: a typed search, an armed button, an open More. False: nothing is left to undo, so the card may close.
    public bool Escape(bool inSearch, bool inMore)
    {
        if (!_open) return false;
        if (inSearch && _typed != "") { ClearSearch(); return true; }
        if (_restartArmed || _quitArmed) { Disarm(); _changed(); return true; }
        if (MoreOpen && inMore) { MoreOpen = false; _changed(); return true; }
        return false;
    }

    // ---- time
    /// Ms until <see cref="Tick"/> is wanted, or null.
    public double? Wait()
    {
        if (!_open) return null;
        var now = _now();
        double? at = null;
        foreach (var t in new double?[] { _refreshAt, _trackAt, _armUntil, _noteUntil, _searchAt, Counting ? now + 1000 : null })
            if (t is { } v && (at is not { } a || v < a)) at = v;
        return at is { } due ? Math.Max(0, due - now) : null;
    }
    bool Counting => Live && MoreOpen && Connected && LookNow().Key == "hiding";

    public void Tick()
    {
        if (!_open) return;
        var now = _now();
        if (_armUntil <= now) Disarm();
        if (_noteUntil <= now) Hush();
        if (_searchAt <= now) { _searchAt = null; _ = RunSearch(false); }
        if (_trackAt <= now) { _trackAt = null; if (Live) { _ = Refresh(); if (Connected) _ = LoadInfo(); } }
        else if (_refreshAt <= now) { _refreshAt = null; _ = Refresh(); }
        _changed();
    }
    void Arm() => _refreshAt = Live && State is not ("off" or "missing") ? _refreshAt ?? _now() + Every : null;
    void ArmOnce(bool restart)
    {
        (_restartArmed, _quitArmed) = (restart, !restart);
        _armUntil = _now() + ArmFor;
        _changed();
    }
    void Disarm() { _restartArmed = _quitArmed = false; _armUntil = null; }

    // ---- the one line that says what happened
    void Tell(string text, bool bad = false, string? raw = null)
    {
        (_note, _noteBad, _noteRaw) = (text, bad, raw ?? "");
        _noteUntil = bad ? null : _now() + NoteFor;
    }
    void Hush() { (_note, _noteBad, _noteRaw) = ("", false, ""); _noteUntil = null; }
    void Fail(string prefix, Said r) => Tell(prefix + SpotifyCardView.Plain(r.Reason), true, r.Reason);
    void Took(Said r, string text) { if (r.Yes("verified")) Tell(text); else Tell(SpotifyCardView.Plain(r.Reason), true, r.Reason); }

    // ---- calls
    sealed record Said(bool Ok, string State, string Reason, JsonObject? O)
    {
        public bool Yes(string key) => SpotifyRules.Bool(O, key);
        public string Note => SpotifyCardView.Say(O, "note");
        /// Spotify itself is not there any more, rather than this one request having failed.
        public bool Gone => !Ok && State is not ("" or "error" or "moved" or "busy" or "connected");
    }
    async Task<Said> Call(string verb, JsonObject? args = null)
    {
        try
        {
            var a = await _call(verb, args ?? new JsonObject());
            if (!a.Ok || a.Result == null) return new(false, "", a.Error ?? "", null);
            return new(SpotifyCardView.Flag(a.Result, "ok") != false, SpotifyCardView.Say(a.Result, "state"), SpotifyCardView.Say(a.Result, "reason"), a.Result);
        }
        catch (Exception e) { return new(false, "", PlatformWords.Why(e), null); }
    }

    void ReadAll()
    {
        _ = Refresh();
        _ = LoadInfo();
        if (Tab == "lib" && _lib == null) _ = LoadLib();
    }

    async Task LoadStatus()
    {
        var life = _life;
        var r = await Call("spotify.status");
        if (life != _life) return;
        if (r.O != null) Status(r.O);
        else Status("missing", $"Spotify controls are not loaded in Mantle ({(r.Reason != "" ? r.Reason : "no reason was given")})");
    }

    async Task Refresh()
    {
        if (!Live) return;
        if (State is "off" or "missing" or "starting") return;
        if (_reading) { _readAgain = true; return; }
        var life = _life;
        _reading = true;
        do
        {
            _readAgain = false;
            if (!Connected) { await LoadStatus(); if (life != _life) return; continue; }
            var r = await Call("spotify.queue");
            if (life != _life) return;
            if (r.Gone) { Status(r.State, r.Reason); continue; }
            if (r.Ok) (_q, _qErr) = (r.O, null); else _qErr = r.Reason;
        } while (_readAgain && Live);
        _reading = false;
        _refreshAt = null;
        Arm();
        _changed();
    }

    /// The player, the window, its memory and whether this song is liked: on opening, on a new song and after an action; never on a timer.
    async Task LoadInfo()
    {
        var (life, run) = (_life, ++_infoRun);
        _infoLoading = true;
        var r = await Call("spotify.info");
        if (life != _life || run != _infoRun) return;
        _infoLoading = false;
        if (r.Ok)
        {
            (_info, _infoErr) = (r.O, "");
            if (r.O!.ContainsKey("window")) _win = r.O["window"];
            if (_busy != "like" || Item != _likeFor) _liked = SpotifyCardView.Flag(r.O, "liked");   // a like on its way keeps only its own song's heart
        }
        else _infoErr = r.O == null ? "Spotify’s state could not be read" + (r.Reason != "" ? ": " + r.Reason : "") : r.Reason != "" ? r.Reason : "Spotify’s state could not be read";
        _changed();
    }

    async Task LoadLib()
    {
        if (_libLoading) return;
        var life = _life;
        _libLoading = true; _libErr = null;
        var r = await Call("spotify.library");
        if (life != _life) return;
        _libLoading = false;
        if (r.Gone) Status(r.State, r.Reason);
        else if (r.Ok) _lib = r.O; else _libErr = r.Reason;
        _changed();
    }

    /// One change at a time. A press while another runs says so; the same press again is ignored.
    async Task Act(string key, string verb, JsonObject? args, Action<Said> done, bool read = true)
    {
        if (_busy != "")
        {
            if (_busy != key) { Tell("Still working on the last change…"); _changed(); }
            return;
        }
        _busy = key;
        Hush();
        _changed();
        var life = _life;
        var r = await Call("spotify." + verb, args);
        if (life != _life) return;
        _busy = "";
        if (r.Gone) Status(r.State, r.Reason);
        done(r);
        _changed();
        if (read) await Refresh();
    }

    // ---- the section
    public void Toggle()
    {
        Expanded = !Expanded;
        if (Live) { if (Connected) ReadAll(); else _ = LoadStatus(); }
        Arm();
        _changed();
    }
    public void SetTab(string tab)
    {
        ClearText();
        Tab = tab == "lib" ? "lib" : "queue";
        if (Live && Connected) { if (Tab == "queue") _ = Refresh(); else if (_lib == null) _ = LoadLib(); }
        _changed();
    }

    // ---- search
    public void Search(string? text)
    {
        _typed = text ?? "";
        var q = _typed.Trim();
        if (q.Length > QueryMax) q = q[..QueryMax];
        if (q == _query) return;
        if (q == "") { ClearText(typed: _typed); _changed(); return; }
        _query = q;
        _searchAt = _now() + TypeWait;
        _changed();
    }
    public void SearchNow() { _searchAt = null; _ = RunSearch(true); }
    public void ClearSearch() { ClearText(); _changed(); }
    void ClearText(string typed = "")
    {
        _typed = typed; _query = _resultsFor = ""; _results = null; _resultsErr = null; _searchAt = null; _searching = false; _searchRun++;
    }
    async Task RunSearch(bool again)
    {
        var q = _query;
        if (q == "" || (!again && q == _resultsFor && _resultsErr == null && _results != null)) return;
        var (life, run) = (_life, ++_searchRun);
        _searching = true;
        _changed();
        var r = await Call("spotify.searchAll", new JsonObject { ["q"] = q });
        if (life != _life || run != _searchRun) return;
        _searching = false;
        if (q != _query) return;   // typed on since: that search is on its way
        (_results, _resultsErr, _resultsFor) = (r.Ok ? r.O : null, r.Ok ? null : r.Reason, q);
        _changed();
    }

    // ---- the rows
    /// A click on a row: jump to it in the queue, or play it.
    public void Play(SpotRow row)
    {
        if (row.Mode is "queued" or "next")
            _ = Act("play:" + row.Uid + row.Uri, "play", new JsonObject { ["uri"] = row.Uri, ["uid"] = row.Uid }, r =>
            {
                if (!r.Ok) Fail("Didn’t play it: ", r);
                else Tell($"Playing “{row.Name}”" + (r.Note != "" ? $" ({r.Note})" : ""));
            });
        else _ = PlayUri(row.Uri, row.Kind, row.Name);
    }
    Task PlayUri(string uri, string kind, string name) =>
        Act("ctx:" + uri, "playUri", new JsonObject { ["uri"] = uri }, r =>
        {
            Player(r);
            if (!r.Ok) Fail("Didn’t play it: ", r);
            else Took(r, "Playing " + (kind == "artist" ? name : $"“{name}”"));
        });
    void Player(Said r)
    {
        if (_info != null && SpotifyRules.At(r.O, "player") is JsonObject p) _info["player"] = p.DeepClone();
    }

    /// One of a row's own buttons (or its key): up, down, remove, add. A key for a button the row does not have does nothing.
    public void Tool(SpotRow row, string id)
    {
        if (row.Tools.FirstOrDefault(t => t.Id == id) is not { Enabled: true }) return;
        var who = new JsonObject { ["uri"] = row.Uri, ["uid"] = row.Uid };
        switch (id)
        {
            case "remove":
                _ = Act("rm:" + row.Uid + row.Uri, "remove", who, r => { if (!r.Ok) Fail("Not removed: ", r); else Took(r, $"Removed “{row.Name}” from the queue"); });
                break;
            case "up" or "down":
                who["dir"] = id;
                _ = Act("mv:" + row.Uid + row.Uri, "move", who, r => { if (!r.Ok) Fail("Not moved: ", r); else Took(r, $"Moved “{row.Name}” {id}"); });
                break;
            case "add":
                _ = Act("add:" + row.Uri, "add", new JsonObject { ["uri"] = row.Uri }, r =>
                {
                    if (!r.Ok) { Fail("Not added: ", r); return; }
                    _added.Add(row.Uri);
                    Took(r, $"Added “{row.Name}” to the queue");
                });
                break;
        }
    }

    // ---- everything else that can be pressed, by its id
    public void Do(string id)
    {
        switch (id)
        {
            case "toggle": Toggle(); break;
            case "more": MoreOpen = !MoreOpen; _quitArmed = false; _changed(); break;
            case "tab:queue": SetTab("queue"); break;
            case "tab:lib": SetTab("lib"); break;
            case "clear": ClearSearch(); break;
            case "again": _qErr = null; _ = LoadStatus(); break;
            case "again:queue": _qErr = null; _changed(); _ = Refresh(); break;
            case "again:lib": _ = LoadLib(); _changed(); break;
            case "again:search": SearchNow(); break;
            case "start" or "restart": _ = Launch(id); break;
            case "openWindow" or "hideWindow": _ = Window(id); break;
            case "quit": _ = Quit(); break;
            case "gameclose": _ = Option(id, "closeOn", SpotifyCardView.GameClose); break;
            case "revive": _ = Option(id, "on", SpotifyCardView.GameBack); break;
            case "autopause": _ = AutoSwitch(); break;
            case LikedId: _ = PlayUri(SpotifyRules.LikedUri, "collection", LikedName); break;
            case "like" or "shuffle" or "repeat": _ = Control(id); break;
        }
    }

    /// Heart, shuffle, repeat. One that cannot act says why instead of doing nothing.
    async Task Control(string id)
    {
        var (heart, sh, rp) = SpotifyCardView.Player(_info, _infoErr, _infoLoading, _liked, "");
        var act = id switch { "like" => heart, "shuffle" => sh, _ => rp };
        if (act == null) return;
        if (!act.Enabled) { Tell(act.Tip, true); _changed(); return; }
        var p = SpotifyRules.At(_info, "player");
        if (id == "like") { await Like(p); return; }
        var on = !sh.On;
        var mode = (SpotifyCardView.RepeatOf(p) + 1) % 3;
        await Act(id, id, id == "shuffle" ? new JsonObject { ["on"] = on } : new JsonObject { ["mode"] = mode }, r =>
        {
            Player(r);
            if (!r.Ok) Fail(act.Text + " didn’t change: ", r);
            else Took(r, id == "shuffle" ? (on ? "Shuffle on" : "Shuffle off") : SpotifyCardView.Repeat(mode));
        });
    }

    /// The playing song's address, as last read ("" for none).
    string Item => SpotifyCardView.Say(SpotifyRules.At(_info, "player"), "item");

    /// Flipped within the click, and put back with the reason if Spotify refuses. The song goes by its address, so a
    /// new song between the read and the click never likes the wrong one.
    async Task Like(JsonNode? player)
    {
        var was = _liked == true;
        var on = !was;
        var args = new JsonObject { ["on"] = on };
        if (SpotifyCardView.Say(player, "item") is { Length: > 0 } item && SpotifyRules.CanAdd(item)) args["uri"] = item;
        if (_busy == "") { _liked = on; _likeFor = Item; }
        await Act("like", "like", args, r =>
        {
            // The song changed while Spotify was answering: the answer is the old song's, so the heart is read anew.
            var moved = Item != _likeFor;
            void Heart(bool? l) { if (!moved) _liked = l; }
            if (moved && Live && Connected) _ = LoadInfo();
            if (!r.Ok) { Heart(was); Fail(on ? "Not saved to Liked Songs: " : "Not removed from Liked Songs: ", r); return; }
            if (r.Yes("dryRun")) { Heart(was); Tell("Test instance: " + r.Reason); return; }
            var now = SpotifyCardView.Flag(r.O, "liked") ?? on;
            Heart(now);
            if (now != on) Tell(on ? "Spotify took it, but the song is not in Liked Songs" : "Spotify took it, but the song is still in Liked Songs", true, r.Reason);
            else Tell(on ? "Saved to Liked Songs" : "Removed from Liked Songs");
        });
    }

    async Task Window(string verb)
    {
        await Act(verb, verb, null, r =>
        {
            if (r.O?.ContainsKey("window") == true) _win = r.O["window"];
            if (r.Yes("dryRun")) Tell("Test instance: " + r.Reason);
            else if (r.Yes("hiding")) Tell(SpotifyCardView.Plain(r.Reason, "Spotify is slow to answer; Mantle keeps trying to hide its window."));
            else if (!r.Ok) Fail(verb == "openWindow" ? "Spotify didn’t open: " : "Not hidden: ", r);
            else Took(r, verb == "openWindow" ? "Spotify’s window is open." : "Spotify is hidden again.");
            if (Live && Connected) _ = LoadInfo();
        });
    }

    /// Quitting stops the music, so the first press only arms it and says so.
    async Task Quit()
    {
        if (!_quitArmed) { ArmOnce(false); return; }
        Disarm();
        await Act("quit", "quit", null, r =>
        {
            if (r.Yes("dryRun")) Tell("Test instance: " + r.Reason);
            else if (!r.Ok) Fail("Spotify didn’t quit: ", r);
            else { _info = _lib = null; _liked = null; Tell(r.Note != "" ? SpotifyCardView.Plain(r.Note) : "Spotify quit.", r.Yes("forced"), r.Note); }
            _ = LoadStatus();
        }, read: false);
    }

    /// Start, or Restart (Spotify runs without Mantle's connection). A restart stops the music: two presses.
    async Task Launch(string verb)
    {
        var again = verb == "restart";
        if (_launching) return;
        if (again && !_restartArmed) { ArmOnce(true); return; }
        Disarm();
        Hush();
        _launching = true;
        var life = _life;
        Status("starting", again ? "Closing Spotify…" : "Starting Spotify…");
        var r = await Call("spotify." + verb);
        if (life != _life) return;
        _launching = false;
        if (r.O == null) Tell($"Spotify was not {(again ? "restarted" : "started")}: {SpotifyCardView.Plain(r.Reason)}", true, r.Reason);
        else if (r.Yes("dryRun")) Tell("Test instance: " + r.Reason);
        else if (!r.Ok) Fail(again ? "Not restarted: " : "Not started: ", r);
        else if (r.Yes("loading")) Tell(r.Note != "" ? SpotifyCardView.Plain(r.Note) : "Spotify is still loading; it connects once it has loaded.", r.Yes("forced"), r.Note);
        else if (r.Note != "") Tell(SpotifyCardView.Plain(r.Note), true, r.Note);
        else if (SpotifyCardView.Flag(r.O, "hidden") == false && r.Reason != "") Tell("Spotify started. " + SpotifyCardView.Plain(r.Reason), !r.Yes("hiding"), r.Reason);
        else Tell(again ? "Spotify restarted. Press play to carry on." : "Spotify started.");
        await LoadStatus();
    }

    /// The two game rules. The switch shows what was asked while the host saves it.
    async Task Option(string verb, string field, string text)
    {
        if (_pending.ContainsKey(verb)) return;
        var on = !OptionOn(verb, field);
        var life = _life;
        _pending[verb] = on;
        _changed();
        var r = await Call("spotify." + verb, new JsonObject { ["on"] = on });
        if (life != _life) return;
        _pending.Remove(verb);
        if (!r.Ok) { Fail("Not changed: ", r); _changed(); return; }
        Tell(text + (on ? ": on" : ": off"));
        await LoadStatus();
    }
    bool OptionOn(string verb, string field) => _pending.TryGetValue(verb, out var p) ? p : SpotifyCardView.Flag(SpotifyRules.At(_status, "revive"), field) != false;

    async Task AutoSwitch()
    {
        if (_autoBusy || _auto == null) return;
        var want = SpotifyCardView.Say(_auto, "state") == "off";
        var life = _life;
        _autoBusy = true; _autoFail = "";
        _changed();
        var r = await Call("autopause.switch", new JsonObject { ["on"] = want });
        if (life != _life) return;
        _autoBusy = false;
        if (!r.Ok) _autoFail = $"Couldn’t turn auto-pause {(want ? "on" : "off")}: {SpotifyCardView.PlainOwn(r.Reason)}";
        else if (r.State != "") _auto = r.O;
        _changed();
    }

    // ---- what to draw
    SpotLook LookNow() => SpotifyCardView.Look(_win, SpotifyCardView.Flag(_info, "visible"), _now());

    /// Spotify runs, and nothing is loaded in it: the session's own title says so for free, else what was read.
    public bool NothingLoaded
    {
        get
        {
            if (!Connected || SpotifyCardView.Say(_shown, "title") != "") return false;
            if (SpotifyRules.At(_info, "player") is JsonObject p) return SpotifyCardView.Flag(p, "hasItem") == false;
            return _q != null ? SpotifyRules.At(_q, "current") == null : _shown != null;
        }
    }

    public SpotView Paint()
    {
        if (!_open || _shown == null) return new SpotView();
        var on = Connected;
        var now = _now();
        var look = LookNow();
        var (hint, hintBad) = SpotifyCardView.Hint(State, _q == null ? 0 : SpotifyCardView.Rows(_q, "queued").Count, on ? look : null);
        var (pause, pauseTip, pauseBad, autoMore, auto) = SpotifyCardView.AutoPause(_auto, _autoBusy);
        var idle = NothingLoaded && _query == "";
        var v = new SpotView
        {
            Show = true, Open = Expanded, Connected = on, Hint = hint, HintBad = hintBad,
            HeadTip = (Expanded ? "Hide" : "Show") + " Up next, Library and search",
            Pause = pause, PauseTip = pauseTip, PauseBad = pauseBad,
            Idle = idle ? new SpotAct(LikedId, SpotifyCardView.PlayLiked, Busy: _busy == "ctx:" + SpotifyRules.LikedUri) : null,
            Note = _note, NoteBad = _noteBad, NoteRaw = _noteRaw,
        };
        if (!Expanded) return v;

        var problem = SpotifyCardView.MoreProblem(_status, _info, _infoErr);
        v = v with
        {
            Items = Items(on),
            MoreOpen = MoreOpen, MoreFlag = problem != "" && !MoreOpen,
            More = new SpotAct("more", "More", (MoreOpen ? "Hide" : "Show") + " window, quit and game options" + (problem != "" && !MoreOpen ? " (something needs a look)" : ""), On: MoreOpen),
        };
        if (on)
        {
            var (heart, shuffle, repeat) = SpotifyCardView.Player(_info, _infoErr, _infoLoading, _liked, _busy);
            var warn = look.Key is "failed" or "unwatched" ? look.Bad : "";
            v = v with
            {
                QueueTab = new SpotAct("tab:queue", "Up next", "What plays next: jump to a song, move or remove it", On: _query == "" && Tab == "queue"),
                LibTab = new SpotAct("tab:lib", "Library", "Liked Songs, your playlists, artists and albums", On: _query == "" && Tab == "lib"),
                Heart = heart, Shuffle = shuffle, Repeat = repeat, RepeatOne = SpotifyCardView.RepeatOf(SpotifyRules.At(_info, "player")) == 2,
                Warn = warn != "" ? SpotifyCardView.Plain(warn) : "", WarnRaw = warn,
                WarnAct = warn != "" && look.Verb == "hideWindow" ? new SpotAct(look.Verb, look.Act, Busy: _busy == look.Verb) : null,
                Typed = _typed, Typing = _typing,
            };
        }
        if (!MoreOpen) return v;

        if (on)
        {
            var (line, lineTip) = SpotifyCardView.MoreLine(_status, _win, _info, _infoErr, _infoLoading, look, now);
            v = v with
            {
                Line = line, LineTip = lineTip,
                Window = new SpotAct(look.Verb, look.Act, look.Verb == "openWindow" ? "Show Spotify’s own window" : "Hide Spotify’s window again; it keeps playing", Busy: _busy == look.Verb),
                Quit = new SpotAct("quit", _quitArmed ? "Click again to quit" : "Quit Spotify", "Close Spotify; the music stops", Armed: _quitArmed, Busy: _busy == "quit"),
                Problem = problem != "" ? SpotifyCardView.Plain(problem) : "", ProblemRaw = problem,
                Fine = problem == "" ? SpotifyCardView.WatchNote(_status, _info) : "",
            };
        }
        var (game, gameBad) = SpotifyCardView.GameLine(_status, now);
        return v with
        {
            Game = game, GameBad = gameBad, Auto = auto, AutoMore = autoMore, AutoFail = auto != null ? _autoFail : "",
            GameClose = new SpotAct("gameclose", SpotifyCardView.GameClose, SpotifyCardView.GameCloseTip, !_pending.ContainsKey("gameclose"), OptionOn("gameclose", "closeOn")),
            GameBack = new SpotAct("revive", SpotifyCardView.GameBack, SpotifyCardView.GameBackTip, !_pending.ContainsKey("revive"), OptionOn("revive", "on")),
        };
    }

    List<SpotItem> Items(bool on)
    {
        if (!on) return new() { new SpotItem(Block: SpotifyCardView.App(_status, _restartArmed)) };
        if (_query != "")
        {
            var stale = _searching && _resultsFor != _query;
            return SpotifyCardView.Results(stale ? null : _results, stale ? null : _resultsErr, _query, _busy, _added);
        }
        return Tab == "lib"
            ? SpotifyCardView.Library(_lib, _libErr, SpotifyCardView.Say(SpotifyRules.At(_info, "player"), "context"), _busy, _added)
            : SpotifyCardView.Queue(_q, _qErr, NothingLoaded, _busy);
    }
}

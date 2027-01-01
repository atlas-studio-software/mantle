using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>One page while it is open: it reads what the page says it needs, turns rows and answers into a
/// <see cref="PageView"/>, and runs every change by one set of rules (ui/settings/kit.js, act): the row shows the new value at
/// once, the answer decides, and what did not take springs back with its reason. Host thread only. Nothing is read, timed or
/// held while it is hidden. The renderer draws <see cref="View"/> and calls <see cref="Change"/>, <see cref="Press"/>,
/// <see cref="Hold"/> and <see cref="Arrange"/>; it decides nothing.</summary>
public sealed class PageSession : IDisposable
{
    readonly HostClock _clock;
    readonly Action<Place>? _go;
    readonly Action<string>? _log;
    readonly PageRun _run;
    readonly Dictionary<string, RowState> _rows = new(StringComparer.Ordinal);
    readonly List<ReadState> _reads;
    readonly List<IDisposable> _held = new();   // subscriptions and the quick-settings lease, while shown
    readonly List<IDisposable> _pushes = new(); // the pushed reads, until the page is closed
    readonly List<IDisposable> _agains = new();
    /// How long a line under a row says that something took.
    public static readonly TimeSpan SaidFor = TimeSpan.FromSeconds(6);
    readonly HashSet<string> _logged = new(StringComparer.Ordinal);
    readonly HashSet<string> _bad = new(StringComparer.Ordinal);   // the reads that failed under something drawn now
    bool _shown, _dead, _in, _more;

    public PageSession(PageDef page, string section, ISettingsRoad road, HostClock clock, Action<Place>? go = null, Action<string>? log = null)
    {
        Def = page; _clock = clock; _go = go; _log = log;
        _run = new PageRun(road, section, page.Id, new Readings());
        _reads = page.Reads.Select(r => new ReadState(r)).ToList();
        View = new PageView(section, page.Id, page.Title, page.Help, Array.Empty<CardView>());
        Refresh();
    }

    public PageDef Def { get; }
    public PageView View { get; private set; }
    /// <see cref="View"/> is a new one.
    public event Action? Changed;

    Readings Now => _run.Readings;

    sealed class ReadState(Read def)
    {
        public readonly Read Def = def;
        public bool Wanted, InFlight, Stale, Again, Tried;
        public int Seq;
        public long EndedMs;
        public TimeSpan? Due;
        public IDisposable? Timer;
    }

    sealed record Note(bool Warn, string Text);

    sealed class RowState(RowDef def)
    {
        public RowDef Def = def;
        public Val Base = def.Start;    // what Windows has, as far as is known
        public bool Fresh;              // Base came from a change, and no read has answered since
        public Val? Kept;
        public bool Busy, Held;
        public Val Want;
        public Val? Next;               // a live slider's newest value, waiting for its turn
        public string? Admin;
        public Note? Said;
        public bool Asking;
        public int Rev;
        public Look? Look;
        public RowView? Last;
        public string? Under;           // the list whose open item this row is in
        public string? Open;            // a list's open item
        public Dictionary<string, ItemState>? Items;
        public string? Token;           // a KeepRow's change
        public long Deadline;
        public bool ZeroAsked;
        public IDisposable? Tick;
        public Val Value => Busy ? Want : Kept ?? Base;
        public void Spring() => Rev++;
    }

    sealed class ItemState
    {
        public ListItem? Item;
        public bool Busy;
        public string? Asking;
        public string? Admin;
        public Note? Said;
    }

    // ---- open, hide, close ----

    /// On screen: everything is read again.
    public void Show()
    {
        if (_dead || _shown) return;
        _shown = true;
        if (_pushes.Count == 0)
            foreach (var r in _reads.Where(r => r.Def.Fold != null))
                foreach (var ev in r.Def.On) _pushes.Add(_run.Road.On(ev, x => _clock.Post(() => Pushed(r, x))));
        foreach (var r in _reads)
        {
            r.Wanted = false;
            if (r.Def.Fold != null) continue;
            foreach (var ev in r.Def.On) _held.Add(_run.Road.On(ev, _ => _clock.Post(() => { if (_shown && r.Wanted) Ask(r); })));
        }
        if (_reads.Any(r => r.Def.QsWatch)) _held.Add(_run.Road.HoldQs());
        foreach (var s in _rows.Values) Fade(s);
        Refresh();
    }

    /// Off screen (another page, a minimised window): no poll, no lease, no question left half asked. Values held on the page stay.
    public void Hide()
    {
        if (_dead || !_shown) return;
        _shown = false;
        Quiet();
        Leave();
        foreach (var s in _rows.Values)
        {
            s.Asking = s.Held = false;
            foreach (var i in s.Items?.Values.AsEnumerable() ?? Array.Empty<ItemState>()) i.Asking = null;
        }
        Refresh();
    }

    /// <summary>The window closed: what was typed or picked and never saved goes (a password above all), and so do old notes and
    /// open list items. What Windows last said stays, so the next opening draws at once.</summary>
    public void Forget()
    {
        if (_dead) return;
        foreach (var s in _rows.Values)
        {
            s.Kept = null; s.Next = null; s.Said = null; s.Open = null; s.Asking = s.Held = false;
            if (s.Def is TextRow { Secret: true }) s.Base = default;
            foreach (var i in s.Items?.Values.AsEnumerable() ?? Array.Empty<ItemState>()) { i.Said = null; i.Asking = null; }
            s.Spring();
        }
        Refresh();
    }

    /// Closed for good. An answer that comes later is dropped.
    public void Dispose()
    {
        if (_dead) return;
        bool was = _shown;
        _dead = true; _shown = false;
        Quiet();
        if (was) Leave();
        Free(_pushes);
        Changed = null;
    }

    /// What the page started for as long as it is looked at stops (a microphone test, a search for devices).
    async void Leave()
    {
        if (Def.Left is not { } left) return;
        try { await left(_run).ConfigureAwait(false); }
        catch (Exception e) { Log(_run.Page, e); }
    }

    void Quiet()
    {
        Free(_held); Free(_agains);
        foreach (var r in _reads)
        {
            r.Timer?.Dispose(); r.Timer = null; r.Due = null;
            r.Seq++; r.InFlight = r.Stale = r.Again = r.Tried = false;
        }
        foreach (var s in _rows.Values) { s.Tick?.Dispose(); s.Tick = null; }
    }
    static void Free(List<IDisposable> l) { foreach (var d in l) d.Dispose(); l.Clear(); }

    // ---- reading ----

    /// Now, or once more when the one on its way is back.
    void Ask(ReadState r)
    {
        if (!_shown || r.Def.Fold != null) return;
        if (r.InFlight) { r.Again = true; return; }
        r.Timer?.Dispose(); r.Timer = null; r.Due = null;
        r.InFlight = true;
        _ = Get(r, ++r.Seq);
    }

    /// Something it tells about has changed: an answer already on its way is from before that, so it is not used.
    void Reread(ReadState r)
    {
        if (r.InFlight) r.Stale = true;
        else if (r.Wanted) Ask(r);
    }

    async Task Get(ReadState r, int seq)
    {
        Reading x;
        try { x = await r.Def.Get(_run).ConfigureAwait(false) ?? Reading.Fail(Words.NoAnswer); }
        catch (Exception e) { Log("read " + r.Def.Name, e); x = Reading.Fail(PlainWords.Broken); }
        _clock.Post(() =>
        {
            if (_dead || seq != r.Seq) return;
            bool stale = r.Stale, again = r.Again;
            r.InFlight = r.Stale = r.Again = r.Tried = false;
            r.EndedMs = _clock.NowMs;
            if (!stale) Put(r.Def.Name, x);
            if ((stale || again) && r.Wanted) Ask(r);
            Refresh();
        });
    }

    /// <summary>"Try again" (<see cref="PageView.Failed"/>): every read that failed under a drawn row is asked once more. A pushed
    /// read has nothing to ask.</summary>
    public void Retry()
    {
        if (!_shown) return;
        foreach (var r in _reads.Where(r => _bad.Contains(r.Def.Name) && r.Wanted && r.Def.Fold == null && !r.Tried)) { r.Tried = true; if (!r.InFlight) Ask(r); }
        Refresh();
    }

    void Put(string name, Reading x)
    {
        Now.Set(name, x);
        foreach (var s in _rows.Values)
            if (s.Def.From == name || s.Def.From == null) s.Fresh = false;
    }

    void Pushed(ReadState r, Reading x)
    {
        if (_dead) return;
        try { Put(r.Def.Name, r.Def.Fold!(Now[r.Def.Name], x)); }
        catch (Exception e) { Log("push " + r.Def.Name, e); Put(r.Def.Name, Reading.Fail(PlainWords.Broken)); }
        Refresh();
    }

    /// Which reads are needed now, and when each is next.
    void Plan()
    {
        if (!_shown) return;
        foreach (var r in _reads)
        {
            if (r.Def.Fold != null) continue;
            bool want = true;
            if (r.Def.When != null)
                try { want = r.Def.When(Now); }
                catch (Exception e) { Log("when " + r.Def.Name, e); }
            if (want && !r.Wanted) { r.Wanted = true; if (r.InFlight) r.Stale = true; else Ask(r); }
            else if (!want && (r.Wanted || !Now[r.Def.Name].IsWaiting))
            {
                r.Wanted = false; r.Seq++; r.InFlight = r.Stale = r.Again = false;
                r.Timer?.Dispose(); r.Timer = null; r.Due = null;
                if (!Now[r.Def.Name].IsWaiting) { Put(r.Def.Name, Reading.Waiting); _more = true; }
            }
            if (!r.Wanted || r.InFlight) continue;
            var due = r.Def.Every;
            if (r.Def.Pace != null)
                try { due = r.Def.Pace(Now); }
                catch (Exception e) { Log("pace " + r.Def.Name, e); }
            if (due == r.Due) continue;
            r.Timer?.Dispose(); r.Timer = null; r.Due = due;
            if (due is { } d)
                r.Timer = _clock.Later(TimeSpan.FromMilliseconds(Math.Max(250, d.TotalMilliseconds) - (_clock.NowMs - r.EndedMs)), () => { if (_shown && r.Wanted) Ask(r); });
        }
    }

    // ---- what a person does ----

    /// A new value for a row: a flipped switch, a pick, a let-go slider, Enter in a box, a chosen folder or tile. Null number = emptied.
    public void Change(string rowId, Val v)
    {
        if (!Usable(rowId, out var s, out var shown)) return;
        bool live = s.Def is SliderRow { Live: true };
        if (!live) s.Held = false;
        // a choice whose options stand side by side: the arrows and Enter are quicker than a write, so the last one pressed is written next
        bool after = live || (s.Def is ChoiceRow && shown.Segmented && s.Admin == null);
        if (shown.Disabled || (s.Busy && !after)) { s.Spring(); Refresh(); return; }
        if (s.Def is SliderRow sl && v.Number is { } n) v = Math.Clamp(n, sl.Min, Math.Max(sl.Min, sl.Max));
        if (v == s.Value) { if (!s.Held) Refresh(); return; }
        if (s.Def is ChoiceRow && shown.Options.All(o => o.Value != v)) { s.Spring(); Refresh(); return; }
        if (s.Def is NumberRow nr && v.Number is { } m && (m < nr.Min || m > nr.Max))
        {
            s.Said = new Note(true, (nr.Min, nr.Max) switch
            {
                ({ } lo, { } hi) => $"It has to be from {new Val(lo)} to {new Val(hi)}",
                ({ } lo, _) => $"It has to be {new Val(lo)} or more",
                var (_, hi) => $"It has to be {new Val(hi)} or less",
            });
            s.Spring(); Refresh(); return;
        }
        if (s.Busy) { s.Next = s.Want = v; Refresh(); return; }
        Do(s, v, s.Def.Write);
    }

    /// A button: a row's own (<paramref name="action"/> null), an item's (<paramref name="itemKey"/>), "keep" or "back" on a <see cref="KeepRow"/>, "shuffle" (with the pressed chip as <paramref name="itemKey"/>) or "credit" on a grid.
    public void Press(string rowId, string? action = null, string? itemKey = null)
    {
        if (!Usable(rowId, out var s, out var shown) || shown.Disabled || s.Busy) return;
        switch (s.Def)
        {
            case ListRow list: PressItem(s, list, itemKey, action); break;
            case ButtonRow b:
                if (b.Confirm != null && !s.Asking) { s.Asking = true; s.Said = null; Refresh(); }
                else if (b.Go != null) { s.Asking = false; Refresh(); _go?.Invoke(b.Go); }
                else Do(s, s.Value, b.Windows != null ? WriteMore.WindowsPage(_ => b.Windows) : b.Write);
                break;
            case KeepRow k when shown.KeepOrBack && s.Token != null:
                var make = action == "back" ? k.Back : k.Keep;
                Do(s, action == "back" ? "Put back" : "Kept", make?.Invoke(s.Token));
                break;
            case WallpaperGridRow g when action == "credit": Do(s, s.Value, g.Credit); break;
            // the write is given the chip that is pressed (none for All); the chosen photo stays what it was until the answer says
            case WallpaperGridRow g: Do(s, s.Value, g.Shuffle, new Val(itemKey)); break;
        }
    }

    /// A slider is being dragged: answers do not move it. A <see cref="Change"/> ends it, except on a live slider.
    public void Hold(string rowId, bool on)
    {
        if (!Usable(rowId, out var s, out _) || s.Held == on) return;
        s.Held = on;
        if (!on) Refresh();
    }

    /// A screen was dragged somewhere on the map.
    public void Arrange(string rowId, string key, double x, double y)
    {
        if (!Usable(rowId, out var s, out var shown) || s.Def is not DisplayMapRow { Arrange: { } to }) return;
        if (shown.Disabled || s.Busy) { s.Spring(); Refresh(); return; }
        Do(s, s.Value, Guard(() => to(key, x, y), rowId));
    }

    bool Usable(string id, out RowState s, out RowView shown)
    {
        shown = null!;
        if (_dead || !_rows.TryGetValue(id, out s!)) { s = null!; return false; }
        return (shown = View.Row(id)!) != null;
    }

    Write? Guard(Func<Write> make, string id)
    {
        try { return make(); }
        catch (Exception e) { Log(id, e); return new Write((_, _) => Task.FromResult(Answer.No(PlainWords.Broken))); }
    }

    // ---- the one write path ----

    void Do(RowState s, Val want, Write? w, Val? given = null)
    {
        if (w == null) { s.Spring(); Refresh(); return; }
        s.Asking = false; s.Said = null;
        if (w.Keeps)
        {
            s.Kept = want;
            Refresh(); return;
        }
        s.Busy = true; s.Want = want; s.Admin = w.Admin;
        Refresh();
        _ = Run(w, given ?? want, s.Def.Id, a => Ended(s, want, w, a));
    }

    async Task Run(Write w, Val v, string id, Action<Answer> then)
    {
        Answer a;
        try { a = await w.Run(_run, v).ConfigureAwait(false) ?? Answer.No(Words.NoAnswer); }
        catch (Exception e) { Log(id, e); a = Answer.No(PlainWords.Broken); }
        _clock.Post(() => { if (!_dead) then(a); });
    }

    /// The note under the row, and whether it took.
    static bool Took(Answer a, out Note? said)
    {
        said = a.Cancelled ? new Note(false, Words.Cancelled)
            : !a.Ok ? new Note(true, string.IsNullOrWhiteSpace(a.Reason) ? Words.NoReason : a.Reason)
            : a.DryRun ? new Note(false, string.IsNullOrWhiteSpace(a.Reason) ? Words.TestRun : a.Reason)
            : string.IsNullOrWhiteSpace(a.Note) ? null : new Note(false, a.Note);
        return a is { Ok: true, Cancelled: false, DryRun: false };
    }

    /// <summary>A line that says what happened goes by itself after <see cref="SaidFor"/>; one that says why it did not stays
    /// until the next try. Off screen nothing is timed: it starts again when the page is back.</summary>
    void Fade(RowState s)
    {
        if (!_shown) return;
        Fade(() => s.Said, () => s.Said = null);
        foreach (var i in s.Items?.Values.AsEnumerable() ?? Array.Empty<ItemState>()) Fade(() => i.Said, () => i.Said = null);
    }
    void Fade(Func<Note?> now, Action clear)
    {
        if (!_shown || now() is not { Warn: false } said) return;
        _agains.Add(_clock.Later(SaidFor, () => { if (_dead || !ReferenceEquals(now(), said)) return; clear(); Refresh(); }));
    }

    void Ended(RowState s, Val asked, Write w, Answer a)
    {
        bool took = Took(a, out s.Said);
        var next = took ? s.Next : null;   // a drag went on meanwhile; after a refusal it does not
        s.Next = null; s.Busy = false;
        if (took) { s.Base = a.Value ?? asked; s.Fresh = true; }
        if (!took || (s.Base != asked && next == null)) s.Spring();
        if (s.Def is TextRow { Secret: true }) { s.Base = default; s.Spring(); }
        if (next is { } v) { Do(s, v, s.Def.Write); return; }
        After(w, a, took, s.Def.From);
        Fade(() => s.Said, () => s.Said = null);
        Refresh();
    }

    void After(Write w, Answer a, bool took, string? from)
    {
        foreach (var id in w.Clears)
        {
            if (_reads.Find(r => r.Def.Name == id) is { Def.Fold: not null }) Put(id, Reading.Waiting);
            else if (took && _rows.TryGetValue(id, out var c)) { c.Kept = null; c.Said = null; if (c.Def is TextRow { Secret: true }) c.Base = default; c.Spring(); }
        }
        if (a.Cancelled || a.DryRun || a.Same) return;
        foreach (var r in _reads)
            if (r.Def.Name == from || w.Reads.Contains(r.Def.Name)) Reread(r);
        if (took && _shown)
            foreach (var ms in w.AgainMs)
                _agains.Add(_clock.Later(TimeSpan.FromMilliseconds(ms), () => { foreach (var r in _reads) Reread(r); }));
    }

    /// Reads that depend on what was just picked: the old answer is about something else, so it goes at once.
    void Depend(IEnumerable<string> names)
    {
        foreach (var r in _reads)
        {
            if (r.Def.Fold != null || !names.Contains(r.Def.Name)) continue;
            Put(r.Def.Name, Reading.Waiting);
            Reread(r);
        }
    }

    // ---- a list's items ----

    void PressItem(RowState s, ListRow list, string? key, string? action)
    {
        if (key == null || s.Items?.GetValueOrDefault(key) is not { Item: { } item, Busy: false } st) return;
        if (item.Actions.FirstOrDefault(a => a.Id == action) is not { Disabled: false } act) return;
        if (act.Opens)
        {
            OpenItem(s, s.Open == key ? null : key);
            return;
        }
        if (act.Confirm != null && st.Asking != act.Id) { st.Asking = act.Id; st.Said = null; Refresh(); return; }
        st.Asking = null; st.Said = null; s.Said = null;
        var w = list.Act == null ? null : Guard(() => list.Act(item, act.Id), s.Def.Id);
        if (w == null) { Refresh(); return; }
        if (w.Keeps) { s.Kept = key; Now.SetValue(s.Def.Id, key); Depend(w.Reads); Refresh(); if (w.Go is { } to) _go?.Invoke(to); return; }
        st.Busy = true; st.Admin = w.Admin ?? act.Admin;
        Refresh();
        _ = Run(w, key, s.Def.Id, a =>
        {
            bool took = Took(a, out st.Said);
            st.Busy = false;
            if (a.Gone) (s.Said, st.Said) = (st.Said, null);
            After(w, a, took, s.Def.From);
            Fade(() => st.Said, () => st.Said = null);
            Refresh();
            if (took && _shown && a.Go is { } to) _go?.Invoke(to);
        });
    }

    void OpenItem(RowState s, string? key)
    {
        s.Open = key;
        Now.SetOpen(s.Def.Id, key);
        Forget(s.Def.Id);   // what was typed under one item never goes to another
        Depend(_reads.Where(r => r.Def.When != null).Select(r => r.Def.Name).ToArray());
        Refresh();
    }

    void Forget(string list)
    {
        foreach (var s in _rows.Values.Where(r => r.Under == list).ToArray())
        {
            s.Tick?.Dispose(); s.Tick = null;
            _rows.Remove(s.Def.Id);
            Now.SetValue(s.Def.Id, default);
            if (s.Open != null) Now.SetOpen(s.Def.Id, null);
            Forget(s.Def.Id);
        }
    }

    // ---- the picture ----

    void Refresh()
    {
        if (_dead) return;
        if (_in) { _more = true; return; }
        _in = true;
        IReadOnlyList<CardView> cards = Array.Empty<CardView>();
        try
        {
            // a row that another one reads (ValueOf) may change it, and an answer may come at once: a few rounds settle it
            for (int i = 0; i < 8; i++)
            {
                _more = false;
                cards = Cards();
                if (!_more) Plan();
                if (!_more) break;
            }
        }
        finally { _in = false; }
        bool failed = _reads.Any(r => _bad.Contains(r.Def.Name) && r.Def.Fold == null), trying = _reads.Any(r => r.Tried);
        if (cards.Count == View.Cards.Count && cards.Zip(View.Cards).All(p => p.First.Title == p.Second.Title && p.First.Rows.Count == p.Second.Rows.Count && p.First.Rows.Zip(p.Second.Rows).All(q => ReferenceEquals(q.First, q.Second)))
            && failed == View.Failed && trying == View.Retrying) return;
        View = View with { Cards = cards, Failed = failed, Retrying = trying };
        Changed?.Invoke();
    }

    List<CardView> Cards()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cards = new List<CardView>();
        _bad.Clear();
        foreach (var g in Def.Groups) Card(g, cards, seen, 0);
        return cards;
    }

    void Card(GroupDef g, List<CardView> cards, HashSet<string> seen, int deep)
    {
        if (g.Made is { } made && deep < 4)
        {
            var from = Now[made.From];
            if (from.IsWaiting) return;
            GroupDef[] groups;
            if (!from.Ok) _bad.Add(made.From);
            if (!from.Ok) groups = new[] { new GroupDef(null, new NoteRow(made.Id, CouldNot(made.ReadLead, from)) { Tone = Tone.Warn }) };
            else
                try { groups = made.Make(Now).ToArray(); }
                catch (Exception e) { Log(made.Id, e); groups = new[] { new GroupDef(null, Broke(made.Id, made.ReadLead)) }; }
            foreach (var x in groups) Card(x, cards, seen, deep + 1);
            return;
        }
        var rows = Rows(g.Rows, seen, null);
        if (rows.Count > 0) cards.Add(new CardView(g.Title, rows));
    }

    List<RowView> Rows(IEnumerable<RowDef> defs, HashSet<string> seen, string? under)
    {
        var rows = new List<RowView>();
        foreach (var d in defs)
        {
            var def = d;
            while (!seen.Add(def.Id)) def = new NoteRow(def.Id + "+", $"Two rows are called {d.Id}, so the second is not shown") { Tone = Tone.Warn };
            if (Row(def, seen, under) is { } v) rows.Add(v);
        }
        return rows;
    }

    static string CouldNot(string lead, Reading r) => PlainWords.Of($"{lead} could not be read: {r.Reason}");
    static NoteRow Broke(string id, string lead) => new(id, $"{lead} could not be shown. {PlainWords.Broken}") { Tone = Tone.Warn };

    RowView? Row(RowDef def, HashSet<string> seen, string? under)
    {
        if (!_rows.TryGetValue(def.Id, out var s) || s.Def.GetType() != def.GetType()) { s?.Tick?.Dispose(); _rows[def.Id] = s = new RowState(def) { Under = under }; }
        s.Def = def;
        var from = def.From == null ? null : Now[def.From];
        bool waiting = from is { IsWaiting: true }, ready = from is null or { Ok: true };
        string? bad = from == null || waiting || ready ? null : CouldNot(def.ReadLead, from);
        if (ready)
            try { s.Look = def.Show?.Invoke(Now) ?? s.Look; if (!s.Fresh && !s.Held && s.Look?.Value is { } v) s.Base = v; }
            catch (Exception e) { Log(def.Id, e); bad = $"{def.ReadLead} could not be shown. {PlainWords.Broken}"; }
        var look = s.Look ?? new Look();
        if (look.Hidden) { s.Tick?.Dispose(); s.Tick = null; return null; }
        if (from is { Ok: false, IsWaiting: false }) _bad.Add(def.From!);

        var options = look.Options ?? (def as ChoiceRow)?.Options ?? Array.Empty<Option>();
        if (def is ChoiceRow && s.Kept is { } kept && ready && options.Count > 0 && options.All(o => o.Value != kept)) s.Kept = null;
        if (def is ColumnsRow && s.Kept is { } column && look.Data is ColumnsData there && there.Columns.All(c => c.Key != column.Text)) s.Kept = null;   // that day is gone
        var value = def is TextPreviewRow { Follows: { } f } ? Now.ValueOf(f) : s.Value;
        bool pending = false;
        if (def is KeepRow)
        {
            pending = Count(s, look.Data as PendingData, out var left);
            if (pending) value = left > 0 ? $"Going back in {left} s" : "Going back…";
            else if (s.Value.ToString().Length == 0) return null;
        }
        if (Now.ValueOf(def.Id) != value) 
        {
            Now.SetValue(def.Id, value); _more = true;
            if (def.Write is { Keeps: true } k) Depend(k.Reads);   // picked, or its option is gone, or it has its first value
        }

        var button = def as ButtonRow;
        var asking = s.Asking ? button?.Confirm : null;
        var admin = s.Busy ? s.Admin : def.Write?.Admin;
        var rv = new RowView(def)
        {
            Label = look.Label ?? def.Label,
            Help = look.Help ?? def.Help,
            Value = bad != null && def is StatusRow ? "—" : value,   // a reading that failed leaves no old value standing
            Tone = look.Tone ?? (def switch { ButtonRow b => b.Tone, NoteRow n => n.Tone, _ => Tone.None }),
            Waiting = waiting,
            Disabled = waiting || bad != null || look.Disabled,
            Busy = s.Busy,
            Reason = Lines(bad ?? (ready ? look.Reason : null), asking?.Warning, s.Said is { Warn: true } w ? w.Text : null),
            Info = Lines(s.Said is { Warn: false } i ? i.Text : admin == null || waiting || bad != null || look.Disabled ? null : s.Busy ? Words.WaitingForAdmin : Words.AskAdmin + admin + ".", s.Said == null ? look.Idle : null, look.Info),
            Shield = def.Write?.Admin != null && !(waiting || bad != null || look.Disabled),   // no question can follow from a row that can't be pressed
            Text = asking?.Text ?? (s.Busy ? look.Working : null) ?? look.Text ?? button?.Text,
            Asking = asking != null,
            Options = options,
            Segmented = def is ChoiceRow c && c.Style != ChoiceStyle.Dropdown && (c.Style == ChoiceStyle.Segmented || (options.Count <= 4 && options.All(o => o.Label.Length <= 14))),
            Items = def is ListRow list ? Items(s, list, look, seen, waiting || bad != null || look.Disabled) : Array.Empty<ItemView>(),
            Empty = def is ListRow l && look.Items is not { Count: > 0 } ? (waiting ? Words.ReadingList(def.ReadLead) : bad == null ? look.Empty ?? l.Empty : null) : null,
            Data = look.Data,
            KeepOrBack = pending,
            Rev = s.Rev,
        };
        return s.Last = s.Last != null && RowView.Same(s.Last, rv) ? s.Last : rv;
    }

    static string? Lines(params string?[] lines)
    {
        var l = lines.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => PlainWords.Of(x!)).Distinct().ToArray();
        return l.Length == 0 ? null : string.Join("\n", l);
    }

    ItemView[] Items(RowState s, ListRow list, Look look, HashSet<string> seen, bool grey)
    {
        var items = look.Items ?? Array.Empty<ListItem>();
        s.Items ??= new(StringComparer.Ordinal);
        foreach (var gone in s.Items.Where(i => !i.Value.Busy && items.All(x => x.Key != i.Key)).Select(i => i.Key).ToArray()) s.Items.Remove(gone);
        return items.DistinctBy(i => i.Key).Select(item =>
        {
            if (!s.Items.TryGetValue(item.Key, out var st)) s.Items[item.Key] = st = new ItemState();
            // a note is about the item as it was
            if (!st.Busy && st.Item != null && !(ItemView.SameItem(st.Item, item) && st.Item.Actions.SequenceEqual(item.Actions))) { st.Said = null; st.Asking = null; }
            st.Item = item;
            var asking = st.Asking == null ? null : item.Actions.FirstOrDefault(a => a.Id == st.Asking)?.Confirm;
            IReadOnlyList<RowView> rows = Array.Empty<RowView>();
            if (s.Open == item.Key && item.Rows != null)
            {
                RowDef[] defs;
                try { defs = item.Rows(Now).ToArray(); }
                catch (Exception e) { Log(list.Id, e); defs = new RowDef[] { Broke($"{list.Id}.{item.Key}.rows", "This part") }; }
                rows = Rows(defs, seen, list.Id);
            }
            return new ItemView($"{list.Id}.{item.Key}", item)
            {
                Busy = st.Busy,
                Reason = Lines(item.Reason, asking?.Warning, st.Said is { Warn: true } w ? w.Text : null),
                Info = Lines(st.Said is { Warn: false } n ? n.Text : st.Busy && st.Admin != null ? Words.WaitingForAdmin : null),
                Rows = rows,
                Actions = item.Actions.Select(a => a with
                {
                    Disabled = a.Disabled || st.Busy || grey,
                    Reason = PlainWords.Of(a.Reason),
                    Text = a.Opens && s.Open == item.Key ? "Close" : asking != null && a.Id == st.Asking ? asking.Text : a.Text,
                }).ToArray(),
            };
        }).ToArray();
    }

    /// The countdown of a change that goes back by itself. At the end the row's read is asked how it went, once.
    bool Count(RowState s, PendingData? p, out long left)
    {
        s.Tick?.Dispose(); s.Tick = null; left = 0;
        if (p == null) { s.Token = null; return false; }
        if (s.Token != p.Token)
        {
            s.Token = p.Token; s.ZeroAsked = false; s.Said = null; s.Base = default;
            s.Deadline = _clock.NowMs + (long)p.LeftMs;
        }
        long ms = s.Deadline - _clock.NowMs;
        left = Math.Max(0, (ms + 999) / 1000);
        if (!_shown) return true;
        if (left > 0) s.Tick = _clock.Later(TimeSpan.FromMilliseconds(ms - (left - 1) * 1000), Refresh);
        else if (!s.ZeroAsked)
            s.Tick = _clock.Later(TimeSpan.FromMilliseconds(Math.Max(1, ms + 250)), () =>
            {
                s.ZeroAsked = true;
                foreach (var r in _reads) if (r.Def.Name == s.Def.From) Reread(r);
            });
        return true;
    }

    /// Once per place: a page that is read every second must not fill the log. No values and no names: only where and what kind.
    void Log(string where, Exception e)
    {
        if (_logged.Add(where + e.GetType().Name)) _log?.Invoke($"settings page {_run.Section}/{_run.Page}: {where}: {e.GetType().Name}");
    }
}

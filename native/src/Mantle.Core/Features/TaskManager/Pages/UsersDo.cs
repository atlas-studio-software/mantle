using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

// What the Users page does: to a session (connect, disconnect, sign out) and to one process of a user.
public sealed partial class UsersPage
{
    private const int NoteMs = 15_000;
    private const string
        NobodyThere = "That user is no longer signed in (or the Users page has not read the sessions yet).",
        StillMaking = "The last change to this user is still being made. Try again in a moment.",
        NoPath = "Windows did not let Mantle see where its file is",
        AccountsPage = "ms-settings:otherusers";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(8);

    /// Busy notes have no end of their own: they stay until what they tell of is over.
    private sealed record Local(RowNote Note, double At, bool Stays);

    private readonly Dictionary<string, Local> _notes = new(StringComparer.Ordinal);
    private readonly HashSet<(string Key, string Action)> _busy = new();

    private double Now => Shell.Host.Clock.Time.GetUtcNow().ToUnixTimeMilliseconds();
    private UserRow? Chosen => _table.SelectedRow;

    // ------------------------------------------------------------------ the buttons and the menus

    public override IReadOnlyList<PageCommand> Commands => new[]
    {
        new PageCommand("disconnect", "Disconnect", UserIcons.Disconnect) { Off = Chosen is { } r ? WhyNoDisconnect(r.Person) : "Disconnect (choose a user first)" },
        new PageCommand("manage", "Manage user accounts", UserIcons.User) { Tip = "Open the Settings page to manage user accounts" },
    };

    private string? WhyNoDisconnect(UserRow u) => u.Gone ? $"{NameOf(u)} is already disconnected" : null;

    public override IReadOnlyList<MenuItem> RowMenu(TableItem row)
    {
        if (row is not TableItem<UserRow> { Row: { } r } it) return Array.Empty<MenuItem>();
        if (r.IsUser)
            return new[]
            {
                new MenuItem(it.Open ? "Collapse" : "Expand", "toggle") { Off = r.Procs.Count > 0 ? null : "No processes were reported for this user" },
                MenuItem.Separator,
                new MenuItem("Connect", "connect") { Off = r.Self ? "This is your own session: you are already connected to it" : null },
                new MenuItem("Disconnect", "disconnect") { Off = WhyNoDisconnect(r) },
                new MenuItem("Sign off", "signoff"),
                MenuItem.Separator,
                new MenuItem("Manage user accounts", "manage"),
            };
        var noPath = string.IsNullOrEmpty(r.Path) ? NoPath : null;
        return new[]
        {
            new MenuItem("End task", "end") { Keys = "Delete", Off = TaskShell.WhyNeverEnded(r.Pid, r.File) },
            MenuItem.Separator,
            new MenuItem("Go to details", "details"),
            new MenuItem("Open file location", "reveal") { Off = noPath },
            new MenuItem("Search online", "search"),
            new MenuItem("Properties", "properties") { Off = noPath },
        };
    }

    /// Delete ends a process. On a user it does nothing: signing somebody out has to be asked for by name.
    public override ValueTask<OpAnswer>? EndTask() => Chosen is { IsUser: false } p ? EndAsync(p) : null;

    public override async ValueTask<OpAnswer> DoAsync(string id, TableItem? row)
    {
        if (id == "manage") return await ManageAsync().ConfigureAwait(true);
        var item = (row ?? _table.Selected) as TableItem<UserRow>;
        if (item?.Row is not { } r) return OpAnswer.No("Choose a user first.");
        switch (id)
        {
            case "toggle": _table.Toggle(item.Key); return OpAnswer.Yes;
            case "connect" or "disconnect" or "signoff": return await SessionAsync(r.Person, id).ConfigureAwait(true);
        }
        if (r.IsUser) return OpAnswer.No(TaskCalls.NoCommand(id));
        switch (id)
        {
            case "end": return await EndAsync(r).ConfigureAwait(true);
            case "details": Shell.Go("details", new PageArg(r.Pid, r.Created)); return OpAnswer.Yes;
            case "search":
                var name = r.File.Length > 0 ? r.File : r.Name;
                return await OnRow(r, id, () => Shell.OutsideAsync(Outside.Url, "https://www.bing.com/search?q=" + Uri.EscapeDataString(name.Length > 200 ? name[..200] : name), "The search did not open")).ConfigureAwait(true);
            case "reveal" or "properties" when string.IsNullOrEmpty(r.Path): return OpAnswer.No(NoPath + ".");
            case "reveal": return await OnRow(r, id, () => Shell.OutsideAsync(Outside.Reveal, r.Path!, "The file location did not open")).ConfigureAwait(true);
            case "properties":
                return await OnRow(r, id, () => Shell.OpAsync(new Op("taskmgr.properties", new JsonObject { ["path"] = r.Path }) { Head = "Properties did not open" })).ConfigureAwait(true);
        }
        return OpAnswer.No(TaskCalls.NoCommand(id));
    }

    private async ValueTask<OpAnswer> ManageAsync()
    {
        if (Shell.Test) return new OpAnswer(true, "Test Mantle: Settings > Accounts > Other users was not opened.") { DryRun = true };
        return await Shell.OutsideAsync(Outside.Run, AccountsPage, "Manage user accounts did not open").ConfigureAwait(true);
    }

    // ------------------------------------------------------------------ a session

    /// Connect, disconnect or sign out. A dry run goes first: it changes nothing, and brings the question or the refusal.
    private async ValueTask<OpAnswer> SessionAsync(UserRow u, string op)
    {
        var who = NameOf(u);
        // the numbers are used again: only the sign-in this row was made from
        if (!_seen.Any(s => s.Session == u.Session && s.User == u.User && s.Logon == u.Logon)) return OpAnswer.No(NobodyThere);
        var (head, busy, done) = op switch
        {
            "connect" => ($"Not connected to {who}", $"Connecting to {who}...", (string?)null),
            "disconnect" => ($"{who} was not disconnected", $"Disconnecting {who}...", $"{who} disconnected"),
            _ => ($"{who} was not signed out", $"Signing out {who}...", $"{who} signed out"),
        };
        if (!_busy.Add((u.Key, "session"))) return OpAnswer.No(StillMaking);
        try
        {
            Write(u, new RowNote("Asking Windows..."), stays: true);     // up to 8 s before the question comes
            var first = await Send(dry: true, yes: false).ConfigureAwait(true);
            Unwrite(u);
            var asked = first.NeedsConfirm;
            if (!first.Ok && !asked) return Tell(u, Headed(first));
            var q = asked
                ? new Question(first.Title ?? first.Reason ?? "Are you sure?", first.Text) { Ok = first.Button ?? "OK", Danger = true, Check = first.Check }
                : op switch
                {
                    "disconnect" => new Question("Disconnect user", "Are you sure you want to disconnect the selected user(s)?") { Ok = "Disconnect user", Danger = true },
                    "signoff" => new Question("Do you want to continue?", "If you sign out a user, the user's unsaved data might be lost.") { Ok = "Sign out user", Danger = true },
                    _ => null,
                };
            if (q is not null && !(await Shell.Asks.AskAsync(q).ConfigureAwait(true)).Yes) return OpAnswer.Cancel;
            if (Shell.Test) return Tell(u, asked ? Headed(await Send(dry: true, yes: true).ConfigureAwait(true)) : first with { DryRun = true });

            Write(u, new RowNote(busy), stays: true);
            var a = await Send(dry: false, yes: q is not null).ConfigureAwait(true);
            Unwrite(u);
            if (!a.Ok) return Tell(u, Headed(a));
            if (done is not null) Write(u, new RowNote(done, NoteLook.Good));
            _ = Shell.RefreshAsync();
            return a.DryRun ? Tell(u, a) : OpAnswer.Yes;
        }
        finally { _busy.Remove((u.Key, "session")); }

        OpAnswer Headed(OpAnswer a) => a.Ok || a.Cancelled ? a : a with { Reason = $"{head}: {a.Reason ?? "Windows gave no reason"}" };

        ValueTask<OpAnswer> Send(bool dry, bool yes)
        {
            var args = new JsonObject { ["op"] = op, ["session"] = u.Session, ["user"] = u.User, ["logon"] = u.Logon };
            if (dry) args["dryRun"] = true;
            if (yes) args["confirmed"] = true;
            return Shell.Calls.AskAsync("taskmgr.userop", args, Wait);
        }
    }

    // ------------------------------------------------------------------ a process

    private async ValueTask<OpAnswer> EndAsync(UserRow p)
    {
        if (TaskShell.WhyNeverEnded(p.Pid, p.File) is { } never) return Tell(p, OpAnswer.No($"{TaskShell.NotEnded}: {never}"));
        return await OnRow(p, "end", async () =>
        {
            Write(p, new RowNote("Ending..."), stays: true);
            var a = await Shell.EndAsync(new[] { (p.Pid, p.Created) }, late => Tell(p, late)).ConfigureAwait(true);
            // it stays until the row goes, or until the shell says that it is still there
            if (!a.Ok || a.DryRun) Unwrite(p);
            return a;
        }).ConfigureAwait(true);
    }

    // ------------------------------------------------------------------ what came of it, on the row

    private async ValueTask<OpAnswer> OnRow(UserRow r, string action, Func<ValueTask<OpAnswer>> go)
    {
        if (!_busy.Add((r.Key, action))) return OpAnswer.Cancel;
        try
        {
            Unwrite(r);
            return Tell(r, await go().ConfigureAwait(true));
        }
        finally { _busy.Remove((r.Key, action)); }
    }

    private OpAnswer Tell(UserRow r, OpAnswer a)
    {
        if (a.Cancelled || a.Told || a.Quiet) return a;
        // no row to write it on: the page says it
        if (!(r.IsUser ? _seen.Any(s => s.Session == r.Session) : World.Find(r.Pid, r.Created) is not null && _table[r.Of!.Key] is { Open: true })) return a;
        var setUp = a.NeedsAdmin && !Shell.Calls.HasAdmin && Shell.Host.SetUpAdmin is not null;
        Write(r, a.Ok
            ? new RowNote(a.Reason ?? "Test Mantle: nothing was done.")
            : new RowNote(a.Reason ?? "It did not work, and no reason came back.", NoteLook.Bad, setUp ? TaskShell.SetUpDo : null, setUp ? "Set up administrator access" : null));
        return a with { Told = true };
    }

    private void Unwrite(UserRow r) { if (_notes.Remove(r.Key)) _table.Again(); }

    private void Write(UserRow r, RowNote note, bool stays = false)
    {
        _notes[r.Key] = new Local(note, Now, stays);
        _table.Again();
        if (!stays) Shell.Host.Clock.Later(TimeSpan.FromMilliseconds(NoteMs + 50), () => _table.Again());
    }

    private RowNote? NoteOf(UserRow r)
    {
        if (!Attached || !_notes.TryGetValue(r.Key, out var own)) return null;
        if (own.Stays || Now - own.At <= NoteMs) return own.Note;
        _notes.Remove(r.Key);
        return null;
    }

    /// Notes of rows that are gone go with them.
    private void Forget()
    {
        if (_notes.Count == 0 || World.Snap is null) return;
        var live = _users.Select(u => u.Key).Concat(World.Snap.Procs.Select(p => "p" + p.Key)).ToHashSet(StringComparer.Ordinal);
        foreach (var k in _notes.Keys.Where(k => !live.Contains(k)).ToArray()) _notes.Remove(k);
    }
}

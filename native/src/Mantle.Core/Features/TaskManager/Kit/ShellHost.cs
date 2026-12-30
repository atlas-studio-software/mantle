using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager.Kit;

/// <summary>All the shell needs from the app around it. A test hands in its own.</summary>
public sealed record TaskShellHost(Func<string, JsonObject, TimeSpan, ValueTask<PlatformReply>> Call, HostClock Clock)
{
    /// The administrator helper. Null = this Mantle has none (Helper/AdminHelper.cs fills all three).
    public Func<string, JsonObject, TimeSpan, ValueTask<PlatformReply>>? Admin { get; init; }
    /// Whether it is set up and current now: it can become so while Mantle runs. Null = as soon as <see cref="Admin"/> is there.
    public Func<bool>? AdminReady { get; init; }
    /// Sets the administrator helper up (Windows asks once). Null = this Mantle cannot.
    public Func<ValueTask<OpAnswer>>? SetUpAdmin { get; init; }
    /// A saved choice, by its name.
    public Func<string, JsonNode?> Load { get; init; } = _ => null;
    /// Saves one: null, or why it was not saved.
    public Func<string, JsonNode, ValueTask<string?>> Save { get; init; } = (_, _) => new((string?)null);
    /// What the window before this one saw last, or null: the shell shows it until its own first list is there.
    public Func<LastSeen?> TakeLast { get; init; } = () => null;
    /// The shell is let go and leaves what it saw last. In memory only: it holds the names of programs.
    public Action<LastSeen> KeepLast { get; init; } = _ => { };
    /// Nothing is done: every action only says what it would do.
    public bool Test { get; init; }
    public int MantlePid { get; init; }
    /// Never a name, a path or a title in here.
    public Action<string> Log { get; init; } = _ => { };
    /// Something outside Mantle: null, or why it did not happen.
    public Func<Outside, string, ValueTask<string?>> Open { get; init; } = (_, _) => new("this Mantle cannot do that yet");
    /// "Open file location" in Mantle Files: null when its window opened on the folder, else why not (<see cref="FilesOff"/>).
    /// Null = this Mantle has no Files; File Explorer does it and there is nothing to say.
    public Func<string, ValueTask<string?>>? InFiles { get; init; }
    public const string FilesOff = "Mantle Files is switched off";
    /// An app's picture by the program's path: a data: URL, or null when Windows has none.
    public Func<string, ValueTask<string?>> Icon { get; init; } = _ => new((string?)null);
    /// Puts the task manager's window away ("Minimize on use").
    public Action Minimize { get; init; } = () => { };
    /// The window in front is this one (its handle in digits) or belongs to it, as its dialog does. Never asked in a test run.
    public Func<string, bool>? InFront { get; init; }
    /// Windows' open-file box, for "Browse...".
    public Func<ValueTask<Browsed>> Browse { get; init; } = () => new(new Browsed(null, "this Mantle has no file box yet"));
}

/// <summary>What <see cref="TaskShellHost.Open"/> can be asked for.</summary>
public enum Outside
{
    /// A web page, in the person's browser.
    Url,
    /// The folder a file is in, with the file chosen.
    Reveal,
    /// A program of Windows' own, by its path.
    Run,
    /// Words onto the clipboard.
    Copy,
}

/// <summary>A key with what is held down with it. Letters are upper-case; the others go by name: "Tab", "F5", "Escape", "Delete".</summary>
public readonly record struct KeyPress(string Key, bool Ctrl = false, bool Shift = false, bool Alt = false);

/// <summary>What the window does after a key.</summary>
public enum ShellAsk { None, Handled, FocusSearch, FocusTable }

/// <summary>What changed: draw only that.</summary>
[Flags]
public enum ShellPart
{
    None = 0, Rail = 1, Page = 2, Bar = 4, State = 8, Notes = 16, Menu = 32, Numbers = 64, Search = 128, Settings = 256, All = 511,
}

public sealed record RailEntry(string Id, string Title, string Icon, PagePlace Place, bool Here);

/// <summary>How the rail is: all of it, icons only, or all of it over the page (a narrow window).</summary>
public enum RailLook { Open, Icons, Over }

public enum StateKind { Ready, Reading, TooOld, Failed, Empty, NoResults }

/// <summary>What is in place of the list. <paramref name="Do"/> is the button's command for <see cref="TaskShell.PickAsync"/>.</summary>
public sealed record PageState(StateKind Kind, string? Text = null, string? Do = null, string? DoLabel = null)
{
    public static PageState Ready { get; } = new(StateKind.Ready);
}

/// <summary>A line under the page's title. A quiet one has no warning sign.</summary>
public sealed record ShellNote(string Id, string Text)
{
    public bool Quiet { get; init; }
    public string? Do { get; init; }
    public string? DoLabel { get; init; }
    public string? DoTip { get; init; }
}

/// <summary>The menu that is open. <paramref name="Owner"/> is what it hangs from: "row", "head", "more" or "cmd:" and the button.</summary>
public sealed record ShellMenu(string Owner, MenuModel Model, TableItem? Row);

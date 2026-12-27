using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.RamReclaim;

/// <summary>One Windows piece Mantle replaces (lib/features/_ramreclaim-core.js PIECES; every word is Electron's).
/// <c>switch</c>: Mantle may turn it off (HKCU, no administrator, undone on every road). <c>listed</c>: needs administrator
/// rights, a policy or removing a package, so it is shown and the user decides. <c>kept</c>: no safe way exists, said why.
/// <paramref name="Procs"/>: the root processes whose memory (with their child processes) is the piece's.</summary>
public sealed record RamPiece(string Id, string Kind, string Label, string Help, IReadOnlyList<string> Procs)
{
    public string? Action { get; init; }
    public string? Breaks { get; init; }
    public string? How { get; init; }
    public string? Why { get; init; }
    public bool Admin { get; init; }
    public bool Removal { get; init; }
    public string Hive { get; init; } = RamPieces.Hkcu;
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Type { get; init; } = RamPieces.Dword;
    public uint Target { get; init; }
    public bool DefaultOn { get; init; }
    public bool KeepAcrossSignOut { get; init; }
    public string? Effect { get; init; }
    public string? RamNote { get; init; }
    public bool IsSwitch => Kind == "switch";
}

/// <summary>The fixed table, and the allowlist made from it: the only values Mantle may ever write. tools/ramreclaim-undo.ps1
/// carries the same list and reads the same journal (RamReclaimUndoScriptTests holds the two together).</summary>
public static class RamPieces
{
    public const string Hkcu = "HKCU", Dword = "REG_DWORD";
    const string Cv = @"Software\Microsoft\Windows\CurrentVersion\";

    public static readonly IReadOnlyList<RamPiece> All = new[]
    {
        new RamPiece("widgets-prelaunch", "switch", "Widgets board, loaded at sign-in",
            "Windows starts its Widgets board at sign-in so it opens fast. Mantle has its own desktop widgets.", new[] { "Widgets.exe" })
        {
            Action = "Don’t load Windows’ Widgets board at sign-in",
            Breaks = "Windows’ Widgets board (Win+W) may take a moment longer to open the first time.",
            Key = Cv + "Dsh", Name = "IsPrelaunchEnabled", DefaultOn = true, KeepAcrossSignOut = true, Effect = "next sign-in",
        },
        new RamPiece("search-highlights", "switch", "Search highlights",
            "Windows’ search fetches the day’s pictures and trending searches in the background. Mantle’s search (Win+S) never shows them.", new[] { "SearchHost.exe" })
        {
            Action = "Turn off Windows’ search highlights",
            Breaks = "Windows’ own search window shows no pictures or trending searches.",
            Key = Cv + "SearchSettings", Name = "IsDynamicSearchBoxEnabled", DefaultOn = true, KeepAcrossSignOut = true, Effect = "next sign-in",
            RamNote = "Stops Windows’ search waking up to fetch them; its window stays loaded",
        },
        new RamPiece("lockscreen-widgets", "switch", "Widgets on the lock screen",
            "The weather and other widgets on the lock screen keep Windows’ widget service running.", new[] { "WidgetService.exe" })
        {
            Action = "Turn off widgets on the lock screen",
            Breaks = "The lock screen shows no weather or widgets. Mantle does not replace the lock screen, so this is your call.",
            Key = Cv + "Lock Screen", Name = "LockScreenWidgetsEnabled", KeepAcrossSignOut = true, Effect = "next lock",
        },
        new RamPiece("search-window", "listed", "Windows’ search window",
            "Windows keeps its search window and its web view loaded all the time, even though Win+S opens Mantle’s search. The search index stays on either way: Mantle’s search uses it.", new[] { "SearchHost.exe" })
        {
            Admin = true, Action = "Turn off Windows’ search window",
            How = "The \"Fully disable Search UI\" policy (DisableSearch = 1 in HKLM\\SOFTWARE\\Policies\\Microsoft\\Windows\\Windows Search).",
            Why = "Needs administrator rights, and Mantle could not undo it after a crash without asking you again. Microsoft lists the policy for Pro and up; not tried on Home.",
            Breaks = "With Mantle closed, Win+S and the Start menu have no search until it is undone.",
        },
        new RamPiece("widgets-all", "listed", "Windows’ Widgets, completely",
            "Turns Windows’ Widgets off for every account on this PC.", new[] { "Widgets.exe", "WidgetService.exe" })
        {
            Admin = true, Action = "Turn off Windows’ Widgets completely",
            How = "The \"Allow widgets\" policy (AllowNewsAndInterests = 0 in HKLM\\SOFTWARE\\Policies\\Microsoft\\Dsh).",
            Why = "Needs administrator rights and is a policy, so it stays your call.",
            Breaks = "No Widgets board and no lock screen widgets until it is undone.",
        },
        new RamPiece("widgets-package", "listed", "Remove Windows’ Widgets app",
            "Uninstalls the Windows Web Experience Pack, the app behind Widgets.", new[] { "Widgets.exe", "WidgetService.exe" })
        {
            Removal = true, Action = "Remove Windows’ Widgets app",
            How = "Remove-AppxPackage on MicrosoftWindows.Client.WebExperience (your account only).",
            Why = "Removes an app: getting it back means reinstalling it from the Microsoft Store, so Mantle never does it on its own.",
            Breaks = "No Widgets at all until it is reinstalled from the Store.",
        },
        new RamPiece("start-menu", "kept", "Windows’ Start menu",
            "Stays loaded. Windows has no setting that stops it, and it is your Start menu whenever Mantle is closed.", new[] { "StartMenuExperienceHost.exe" }),
    };

    public static readonly IReadOnlyList<RamPiece> Switches = All.Where(p => p.IsSwitch).ToArray();

    /// A piece taken out of the table moves here ((key, name)), so an old journal entry for it is still put back. It goes on
    /// tools/ramreclaim-undo.ps1's list too. Empty today.
    public static readonly IReadOnlyList<(string Key, string Name)> Retired = Array.Empty<(string, string)>();

    static readonly HashSet<string> Values = Switches.Select(p => (p.Key, p.Name)).Concat(Retired)
        .Select(v => $"{v.Key}|{v.Name}".ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);

    /// Every allowed value as "key|name", lower case: the form tools/ramreclaim-undo.ps1 writes them in.
    public static IReadOnlyCollection<string> AllowList => Values;

    public static RamPiece? ById(string? id) => All.FirstOrDefault(p => p.Id == id);

    public static bool Allowed(string? hive, string? key, string? name, string? type) =>
        hive == Hkcu && type == Dword && Values.Contains($"{key}|{name}".ToLowerInvariant());

    /// Only a journal entry that names a value in the table is ever acted on.
    public static bool Allowed(JsonObject? e) => e != null && Allowed(RamJournal.Str(e, "hive"), RamJournal.Str(e, "key"), RamJournal.Str(e, "name"), RamJournal.Str(e, "type"));

    /// Whether the entry is this piece's own value (an entry under its id that names another one is not its undo record).
    public static bool Is(RamPiece p, JsonObject e) => Allowed(e)
        && string.Equals(RamJournal.Str(e, "key"), p.Key, StringComparison.OrdinalIgnoreCase)
        && string.Equals(RamJournal.Str(e, "name"), p.Name, StringComparison.OrdinalIgnoreCase);
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager.Kit;

/// <summary>What "Browse..." brought back: a path, a no, or why it did not open.</summary>
public sealed record Browsed(string? Path, string? Why = null);

/// <summary>"Create new task": a line to run, the lines run before, and the tick for administrator rights.</summary>
public sealed class RunTaskBody : AskBody
{
    public const string Heading = "Create new task";
    public const string Words = "Type the name of a program, folder, document, or Internet resource, and Windows will open it for you.";
    public const string AdminWords = "Create this task with administrative privileges.";
    public const string Blank = "Type the name of a program, folder, document or Internet resource.";
    public const string TooLong = "That command is too long.";
    public const int MaxHistory = 26, MaxLine = 2048;

    private readonly TaskShell _shell;
    private string _line;
    private bool _busy;

    internal RunTaskBody(TaskShell shell, IReadOnlyList<string> history)
    {
        _shell = shell;
        History = history;
        _line = history.Count > 0 ? history[0] : "";
    }

    /// Newest first.
    public IReadOnlyList<string> History { get; }
    /// The line. It opens on the last one, all of it chosen, so typing replaces it.
    public string Line
    {
        get => _line;
        set { if (_line == value) return; _line = value ?? ""; Failed = null; Redraw(); }
    }
    public bool AsAdmin { get; set; }
    /// Why the last try did not work. The dialog stays open with the line in it.
    public OpAnswer? Failed { get; private set; }
    /// What a test Mantle would have run.
    public string? Would { get; private set; }

    public override string Focus => "body";
    public override bool Ready => !_busy && _line.Trim().Length > 0;
    public override IReadOnlyList<AskButton> Buttons => new[]
    {
        new AskButton("ok", "OK") { Primary = true, Off = !Ready },
        new AskButton("cancel", "Cancel"),
        new AskButton("browse", "Browse...") { Off = _busy },
    };

    public override async ValueTask<bool> PressAsync(string button)
    {
        _busy = true;
        Redraw();
        try { return button == "browse" ? await BrowseAsync().ConfigureAwait(true) : await RunAsync().ConfigureAwait(true); }
        finally { _busy = false; Redraw(); }
    }

    private async ValueTask<bool> BrowseAsync()
    {
        Browsed b;
        try { b = await _shell.Host.Browse().ConfigureAwait(true); }
        catch (Exception e) when (e is not OutOfMemoryException) { b = new Browsed(null, PlatformWords.Why(e)); }
        if (b.Why is { } why) Failed = OpAnswer.No($"Browse did not open: {why}");
        else if (b.Path is { Length: > 0 } path) { Failed = null; _line = path.Any(char.IsWhiteSpace) ? $"\"{path}\"" : path; }
        return false;
    }

    private async ValueTask<bool> RunAsync()
    {
        var line = _line.Trim();
        var a = await _shell.RunLineAsync(line, AsAdmin).ConfigureAwait(true);
        if (!a.Ok)
        {
            Failed = a.Cancelled ? null : a.NeedsAdmin ? a : a with { Reason = $"Windows cannot find '{line}', or it did not start: {a.Reason}" };
            return false;
        }
        if (a.DryRun) Would = a.Reason ?? $"Test Mantle: \"{line}\" was not run.";
        return true;
    }

    /// The saved lines with this one in front: once each, whatever the case, and at most <see cref="MaxHistory"/>.
    public static IReadOnlyList<string> Add(IReadOnlyList<string> history, string line) =>
        history.Where(h => !string.Equals(h, line, StringComparison.OrdinalIgnoreCase)).Prepend(line).Take(MaxHistory).ToArray();

    internal static IReadOnlyList<string> Read(JsonNode? saved) => saved is JsonArray a
        ? a.Where(x => x?.GetValueKind() == JsonValueKind.String).Select(x => x!.GetValue<string>()).Where(x => x.Trim().Length > 0).Take(MaxHistory).ToArray()
        : Array.Empty<string>();

    internal static JsonArray Write(IReadOnlyList<string> history)
    {
        var a = new JsonArray();
        foreach (var h in history) a.Add((JsonNode?)JsonValue.Create(h));
        return a;
    }
}

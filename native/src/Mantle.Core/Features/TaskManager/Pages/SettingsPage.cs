using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>One setting on the page: a choice (<see cref="Choices"/> and <see cref="Value"/>) or a switch (<see cref="On"/>).</summary>
public sealed record SettingRow(string Key, string Label, string Sub)
{
    public IReadOnlyList<(string Id, string Words)> Choices { get; init; } = Array.Empty<(string, string)>();
    public string Value { get; init; } = "";
    /// Null = a choice.
    public bool? On { get; init; }
    /// Why the last change was not kept, on this row.
    public string? Note { get; init; }
    public string Words => Choices.FirstOrDefault(c => c.Id == Value).Words ?? Value;
}

/// <summary>Settings that belong together. The first card has no title.</summary>
public sealed record SettingCard(string Title, IReadOnlyList<SettingRow> Rows);

/// <summary>Task Manager's own settings. A setting whose page is not in this Mantle is not shown. Changes go through the shell,
/// which keeps a setting only when it was saved.</summary>
[TaskPage("settings")]
public sealed class SettingsPage : TaskPage
{
    private const string Prefix = "set:";
    private (string Key, string Why)? _refused;

    public override string Title => "Settings";
    public override string Icon => "M8 5.5a2.5 2.5 0 1 0 0 5a2.5 2.5 0 1 0 0-5M8 1.5v2M8 12.5v2M1.5 8h2M12.5 8h2M3.4 3.4l1.4 1.4M11.2 11.2l1.4 1.4M12.6 3.4l-1.4 1.4M4.8 11.2l-1.4 1.4";
    public override int Order => 90;
    public override PagePlace Place => PagePlace.Foot;
    public override string? Main => "";

    public IReadOnlyList<SettingCard> Cards
    {
        get
        {
            var s = Shell.Settings;
            var pages = Shell.Rail.Where(e => e.Id != Id).Select(e => (e.Id, e.Title)).ToList();
            bool Has(string page) => pages.Any(p => p.Id == page);
            // the saved page may be one this Mantle has not got yet: Task Manager opens on Processes then, and so it says
            var start = Has(s.StartPage) ? s.StartPage : "processes";
            var speeds = new[] { ("high", "High"), ("normal", "Normal"), ("low", "Low"), ("paused", "Paused") };
            var cards = new List<SettingCard>
            {
                new("", new[]
                {
                    Row("startPage", "Default start page", "Choose which page Task Manager opens on") with { Choices = pages, Value = start },
                    Row("updateSpeed", "Real time update speed", "Choose how often the numbers change") with { Choices = speeds, Value = s.UpdateSpeed },
                }),
                new("Window management", new[]
                {
                    Row("alwaysOnTop", "Always on top", "") with { On = s.AlwaysOnTop },
                    Row("minimizeOnUse", "Minimize on use", "Task Manager minimizes after you switch to an app") with { On = s.MinimizeOnUse },
                    Row("hideWhenMinimized", "Hide when minimized", "") with { On = s.HideWhenMinimized },
                }),
            };
            var other = new List<SettingRow>();
            if (Has("users") || Has("details")) other.Add(Row("fullAccountName", "Show full account name", "") with { On = s.FullAccountName });
            if (Has("apphistory")) other.Add(Row("historyAllProcesses", "Show history for all processes", "") with { On = s.HistoryAllProcesses });
            if (other.Count > 0) cards.Add(new("Other options", other));
            cards.Add(new("Efficiency mode", new[] { Row("askBeforeEfficiency", "Ask me before applying Efficiency mode", "") with { On = s.AskBeforeEfficiency } }));
            return cards;
        }
    }

    private SettingRow Row(string key, string label, string sub) =>
        new(key, label, sub) { Note = _refused is { } r && r.Key == key ? r.Why : null };

    /// What a choice's button, or a switch, hands to the shell.
    public static string Set(string key, string value) => $"{Prefix}{key}={value}";
    /// The owner of a choice's menu.
    public static string MenuOf(string key) => Prefix + key;

    public static IReadOnlyList<MenuItem> Menu(SettingRow row) =>
        row.Choices.Select(c => new MenuItem(c.Words, Set(row.Key, c.Id)) { Radio = true, Checked = c.Id == row.Value }).ToList();

    public override void Shown(PageArg? arg) => _refused = null;

    public override async ValueTask<OpAnswer> DoAsync(string id, TableItem? row)
    {
        int at = id.IndexOf('=');
        if (!id.StartsWith(Prefix, StringComparison.Ordinal) || at < 0) return await base.DoAsync(id, row).ConfigureAwait(true);
        string key = id[Prefix.Length..at], value = id[(at + 1)..];
        JsonNode? node = value switch { "true" => JsonValue.Create(true), "false" => JsonValue.Create(false), _ => JsonValue.Create(value) };
        var a = await Shell.SetAsync(key, node).ConfigureAwait(true);
        _refused = a.Ok ? null : (key, a.Reason ?? "not saved");
        Redraw();
        return a.Ok ? a : a with { Told = true };       // the row says it
    }
}

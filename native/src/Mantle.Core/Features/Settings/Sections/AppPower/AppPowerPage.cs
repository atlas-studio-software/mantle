using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>App power (ui/settings/sections/apppower.js): each app with the limits set for it, a Remove per app, Reset all,
/// and Undo for both, which puts back exactly what was removed.</summary>
[PageOf("apppower")]
public static class AppPowerPage
{
    const string Id = "apppower.", NoReason = "Mantle gave no reason";

    public static PageDef Page => new("apppower", "App power")
    {
        Icon = "power", Help = "CPU, memory and graphics limits for apps",
        Reads = [Read.Command("rules", "apppower.rules") with { Every = TimeSpan.FromSeconds(4) }],
        Groups =
        [
            new("Apps with limits",
                new NoteRow(Id + "off", "App power is turned off in Mantle’s features, so these limits are not being applied")
                    { Tone = Tone.Warn, Show = r => r["rules"].No("on") ? new() : Look.Hide },
                new NoteRow(Id + "test", "This is a test copy of Mantle: changes are shown, but apps are left as they are")
                    { Show = r => r["rules"].Ok && r["rules"].Yes("test") ? new() : Look.Hide },
                new ListRow(Id + "rules", "App limits")
                {
                    From = "rules", ReadLead = "The app limits", Keywords = "cpu limit efficiency mode memory limit priority graphics remove",
                    Empty = "No app limits yet. Open the CPU, memory or graphics meter in the top bar to set one.",
                    Show = r => new() { Items = r["rules"].List("rules").Select(Item).ToArray() },
                    Act = (item, _) => Undoable("apppower.forget", new JsonObject { ["key"] = item.Key }, p => new(
                        $"Removed the limits for {item.Label switch { "An app" => "this app", var l => l }}", "It runs normally again",
                        p.Readings["rules"].List("rules").Where(x => x.Text("key") == item.Key).Select(Node).ToArray())),
                }),
            new(null,
                new ButtonRow(Id + "undo", "Undo")
                {
                    Text = "Undo",
                    Show = r => Last(r) is { } u ? new() { Label = u.Label, Help = u.Help } : Look.Hide,
                    Write = new Write(async (p, _) =>
                    {
                        if (Last(p.Readings) is not { } u) return Answer.Done;
                        var r = await p.Road.CommandAsync("apppower.restoreRules", new JsonObject { ["rules"] = new JsonArray([.. u.Rules.Select(x => x?.DeepClone())]) }).ConfigureAwait(true);
                        if (r.Ok) Taken.Remove(p.Readings);
                        return Took(r);
                    }) { Reads = ["rules"] },
                },
                new ButtonRow(Id + "reset", "Reset all")
                {
                    Help = "Removes every app limit and runs every app normally again", Text = "Reset all",
                    SearchLabel = "Reset all app limits", Keywords = "clear remove every limit back to normal",
                    Show = r => r["rules"] switch
                    {
                        { IsWaiting: true } => new() { Disabled = true },
                        { Ok: false } => Look.Off("Reset all needs the list first"),
                        var x when x.List("rules").Count == 0 => new() { Disabled = true, Info = "Nothing to reset" },
                        _ => new(),
                    },
                    Write = Undoable("apppower.resetAll", new JsonObject(), _ => null, a =>
                    {
                        var gone = a.List("removed").Select(Node).ToArray();
                        return new("Removed " + Say.Plural(gone.Length, "app limit"), "Every app runs normally again", gone);
                    }) with { Reads = ["rules"] },
                }),
        ],
    };

    static ListItem Item(Reading x) => new(x.Text("key") ?? "", Say.Words(x, "label") ?? "An app")
    {
        Help = (Say.Words(x, "summary") ?? "Normal") + (x.No("remembered") ? " · Only until Mantle restarts" : ""),
        Actions = [new("forget", "Remove")],
    };
    static JsonNode? Node(Reading x) => JsonObject.Create(x.Body);

    // ---- undo: what the last Remove or Reset all took, for as long as this page is open ----

    sealed record Undo(string Label, string Help, JsonNode?[] Rules);
    static readonly ConditionalWeakTable<Readings, Undo> Taken = new();
    static Undo? Last(Readings r) => Taken.TryGetValue(r, out var u) ? u : null;

    /// Runs the command; once it took, remembers what is gone. The rules are looked up before it is sent: a poll may land first.
    static Write Undoable(string command, JsonObject args, Func<PageRun, Undo?> before, Func<Reading, Undo>? after = null) => new(async (p, _) =>
    {
        var undo = before(p);
        var r = await p.Road.CommandAsync(command, (JsonObject)args.DeepClone()).ConfigureAwait(true);
        if (!r.Ok) return Took(r);
        undo = after?.Invoke(r) ?? undo;
        if (undo is { Rules.Length: > 0 }) Taken.AddOrUpdate(p.Readings, undo); else Taken.Remove(p.Readings);
        return Took(r);
    });
    static Answer Took(Reading r) => r.Ok ? new Answer(true, r.Text("reason")) { DryRun = r.Yes("dryRun") } : Answer.No(r.Reason ?? NoReason);
}

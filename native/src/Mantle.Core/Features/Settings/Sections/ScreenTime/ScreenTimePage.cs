using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;
using Words = ScreenTimeWords;

/// <summary>Screen time (ui/settings/sections/screentime.js): how long each app was in front, today and on each of the last
/// 7 days. Off until it is turned on: the page invites it. No row names the read it lives on, because "the feature is
/// off" and "it could not be read" are both a no, and the page says them differently.</summary>
[PageOf("screentime")]
public static class ScreenTimePage
{
    const string Id = "screentime.", Get = "screentime", Week = Id + "week";
    /// More notes than the feature can have at once (the store's, the helper's, the watch's).
    const int Notes = 6;

    public static PageDef Page => new("screentime", "Screen time")
    {
        Icon = "clock", Help = "How long you spend in each app, today and over the last week",
        Reads = [Read.Command(Get, "usage.screentime.get") with { Every = TimeSpan.FromSeconds(60) }],
        Groups =
        [
            new(null,
                new ToggleRow(Id + "record", "Record screen time")
                {
                    Help = "How long each app is in front, per day", Keywords = "app time usage screen time foreground track record turn off on time spent",
                    Show = r => Kind(r) is ScreenTimeKind.Invite or ScreenTimeKind.Empty or ScreenTimeKind.Shown
                        ? new() { Value = !r[Get].No("on"), Info = Words.Now(r[Get]) }
                        : new() { Disabled = true },
                    Write = Turn(v => v.On),
                },
                new NoteRow(Id + "privacy", "") { Show = r => new() { Label = Words.Privacy(r[Get]) } }),
            new(null,
            [
                When(new NoteRow(Id + "loading", "Reading your screen time…"), ScreenTimeKind.Loading),
                When(new NoteRow(Id + "off", "Power use and screen time is off") { Tone = Tone.Warn }, ScreenTimeKind.FeatureOff, r => new() { Label = r.Reason }),
                When(new NoteRow(Id + "off.where", "Its switch is in Mantle’s tray menu, under Features: Power use and screen time"), ScreenTimeKind.FeatureOff),
                When(new ButtonRow(Id + "retry", "Screen time could not be read")
                {
                    Text = "Try again", Write = new Write((_, _) => Task.FromResult(Answer.Done)) { Reads = [Get] },
                }, ScreenTimeKind.Failed, r => new() { Reason = r.Reason }),
                .. Enumerable.Range(0, Notes).Select(i => new NoteRow(Id + "note" + i, "")
                {
                    Show = r => r[Get].Ok && r[Get].List("notes").Select(n => n.Text("")).Where(n => !string.IsNullOrWhiteSpace(n)).ElementAtOrDefault(i) is { } said ? new() { Label = said } : Look.Hide,
                }),
            ]),
            new(null,
                When(new ButtonRow(Id + "turnon", "Screen time is off")
                {
                    Help = "Turn it on to see how long you spend in each app. It is kept only on this PC, for 30 days, and you can clear it at any time.",
                    Text = "Turn on screen time", Write = Turn(_ => true),
                }, ScreenTimeKind.Invite),
                When(new NoteRow(Id + "empty", "No screen time yet: it builds up as you use apps"), ScreenTimeKind.Empty)),
            new("Today",
                When(new StatusRow(Id + "today", "Today") { SearchLabel = "Screen time today", Keywords = "app time usage today apps hours foreground time spent" },
                    ScreenTimeKind.Shown, r => Look.Of(Words.Duration(r.Num("today.totalSec")))),
                When(new ColumnsRow(Id + "hours", "Today by hour"), ScreenTimeKind.Shown,
                    r => Words.Hours(r.List("today.hours")) is { } hours ? new() { Data = hours, Help = Words.Busiest(r.List("today.hours")) } : Look.Hide),
                When(new ListRow(Id + "today.apps", "Apps today") { Empty = "Nothing recorded yet today" }, ScreenTimeKind.Shown,
                    r => new() { Items = Words.Apps(r.List("today.apps"), r.Num("today.totalSec"), "today") })),
            new("Last 7 days",
                new ColumnsRow(Week, "Screen time, last 7 days")
                {
                    Keywords = "app time usage week days history chart time spent", Write = Write.Keep(),
                    Show = r => Kind(r) == ScreenTimeKind.Shown
                        ? new() { Value = Words.Day(r[Get].List("days"), Today(r), null), Data = Words.Week(r[Get].List("days"), Today(r)) }
                        : Look.Hide,
                },
                new StatusRow(Id + "day", "Today")
                {
                    Show = r => Kind(r) != ScreenTimeKind.Shown ? Look.Hide
                        : Day(r) is { } d ? new() { Label = Words.DayName(d.Text("date"), Today(r)), Value = Words.Duration(d.Num("totalSec")) }
                        : new() { Label = "No day picked", Value = "" },
                },
                new ListRow(Id + "day.apps", "Apps on that day")
                {
                    Empty = "Nothing recorded that day",
                    Show = r =>
                    {
                        if (Kind(r) != ScreenTimeKind.Shown) return Look.Hide;
                        if (Day(r) is not { } d) return new() { Items = [], Empty = "Pick a day above" };
                        bool today = d.Text("date") == Today(r);   // today's own part has every app, a day of the week only its first ones
                        return new() { Items = Words.Apps(today ? r[Get].List("today.apps") : d.List("apps"), d.Num("totalSec"), today ? "today" : "that day") };
                    },
                }),
            new("History",
                new ButtonRow(Id + "clear", "Clear history")
                {
                    Help = "Deletes every day of screen time kept on this PC", Text = "Clear history…",
                    SearchLabel = "Clear screen time history", Keywords = "app time usage screen time foreground history delete erase clear",
                    Confirm = new("Yes, clear it", "Every day kept on this PC is deleted. This can’t be undone. Press again to confirm."),
                    Show = r => Kind(r) switch
                    {
                        ScreenTimeKind.Shown => new() { Working = "Clearing…" },
                        ScreenTimeKind.Empty or ScreenTimeKind.Invite => new() { Disabled = true, Idle = "Nothing is kept yet" },
                        _ => new() { Disabled = true },
                    },
                    Write = new Write(async (p, _) =>
                    {
                        var r = await p.Road.CommandAsync("usage.screentime.clear", null).ConfigureAwait(true);
                        return !r.Ok ? Answer.No(r.Reason ?? "no answer came back") : r.Yes("dryRun") ? new Answer(true, r.Text("reason")) { DryRun = true } : new Answer(true) { Note = Words.Cleared(r) };
                    }) { Reads = [Get] },
                }),
        ],
    };

    static ScreenTimeKind Kind(Readings r) => Words.Kind(r[Get]);
    static string? Today(Readings r) => r[Get].Text("today.date");
    /// The picked day, or today while none is: the row's own value is always today, so at midnight it goes to the new day.
    static string? Picked(Readings r) => Words.Day(r[Get].List("days"), Today(r), r.ValueOf(Week).Text);
    static Reading? Day(Readings r) => Picked(r) is { } day ? r[Get].List("days").First(d => d.Text("date") == day) : null;

    static Write Turn(Func<Val, bool> on) => Write.Command("usage.screentime.set", v => new JsonObject { ["on"] = on(v) }, r => r.Value("on")) with { Reads = [Get] };

    /// The row in one state of the page; hidden in the others.
    static T When<T>(T row, ScreenTimeKind kind, Func<Reading, Look>? look = null) where T : RowDef
        => row with { Show = r => Kind(r) == kind ? look?.Invoke(r[Get]) ?? new() : Look.Hide };
}

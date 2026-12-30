using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>Time &amp; language > Date &amp; time (ui/settings/sections/time.js dateTimePage). The clock itself, its zone and its
/// server are Windows' own; only the four rows with a shield need an administrator.</summary>
[PageOf("time")]
public static partial class DateTimePage
{
    const string Lead = "Date and time", P = "time.datetime.";

    public static PageDef Page => new("datetime", "Date & time")
    {
        Order = 10, Icon = "clock", Help = "Time zones, automatic clock settings, calendar display",
        Reads =
        [
            Read.Verb("time", "systime.get") with { Every = TimeSpan.FromSeconds(15) },
            Read.Verb("zones", "systime.zones", 10000),
            CalendarGroup.Status,   // only its own groups wait for it
        ],
        Groups =
        [
            new(null,
                new StatusRow(P + "now", "Date and time")
                {
                    From = "time", ReadLead = Lead, SearchLabel = "Current date and time", Keywords = "clock now today", Uris = ["ms-settings:dateandtime"],
                    Show = r => new Look { Value = $"{r["time"].Text("now.timeShort") ?? r["time"].Text("now.time")}, {r["time"].Text("now.date")}", Reason = Problems(r["time"]) },
                }),
            new(null,
                new ToggleRow(P + "autoTime", "Set time automatically")
                {
                    From = "time", ReadLead = Lead, Keywords = "ntp internet time sync automatic clock w32time",
                    Show = r => Switch(r["time"].At("autoTime"), AutoTimeHelp(r["time"].At("autoTime"))),
                    Write = Write.Elevated("time.setAutoSync", "turn setting the time automatically on or off", v => new JsonObject { ["on"] = v.On }) with { AgainMs = [400] },
                },
                new ToggleRow(P + "autoZone", "Set time zone automatically")
                {
                    From = "time", ReadLead = Lead, Keywords = "automatic time zone location tzautoupdate",
                    Show = r =>
                    {
                        var z = r["time"].At("autoZone");
                        var look = Switch(z, z.Yes("on") ? "Windows picks the zone from your location" : "You choose the time zone below");
                        return look with { Reason = look.Reason ?? (z.Yes("works") ? null : z.Text("blocked")) };
                    },
                    Write = Write.Elevated("time.setAutoZone", "turn setting the time zone automatically on or off", v => new JsonObject { ["on"] = v.On }) with { AgainMs = [400] },
                },
                new ChoiceRow(P + "zone", "Time zone")
                {
                    From = "time", ReadLead = Lead, Style = ChoiceStyle.Dropdown, Keywords = "timezone utc gmt offset zone", Show = Zone,
                    Write = Change("systime.setZone", v => new JsonObject { ["zone"] = v.Node }),
                },
                new ToggleRow(P + "dst", "Adjust for daylight saving time automatically")
                {
                    From = "time", ReadLead = Lead, Keywords = "dst daylight saving summer time",
                    Show = r =>
                    {
                        var z = r["time"].At("zone");
                        var why = !z.Yes("supportsDst") ? z.Text("dstReason") ?? "this time zone has no daylight saving time"
                            : !z.Yes("writable") ? z.Text("reason") ?? "the time zone cannot be changed" : null;
                        return new Look { Value = z.Yes("dstAuto"), Disabled = why != null, Reason = why == null ? null : "Read only here: " + why };
                    },
                    Write = Change("systime.setDst", v => new JsonObject { ["on"] = v.On }),
                }),
            new(null,
                new ButtonRow(P + "manual", "Set the date and time manually")
                {
                    From = "time", ReadLead = Lead, Text = "Change", Help = "Needs an administrator, as in Windows", Keywords = "change date change time set clock",
                    Show = r => r["time"].Text("clock.reason") is { } why ? Look.Off(why) : new Look(),
                    Write = new Write((p, _) => Task.FromResult(Answer.Now((p.Readings.ValueOf(P + "manual").Number ?? 0) + 1))) { Clears = [P + "manual.date", P + "manual.time"] },
                },
                new TextRow(P + "manual.date", "Date")
                {
                    From = "time", ReadLead = Lead, Help = "Year-month-day, e.g. 2026-09-28", Write = Write.Keep(),
                    Show = r => !Editing(r) ? Look.Hide : Look.Of(r["time"].Text("now.local")?.Split('T')[0]),
                },
                new TextRow(P + "manual.time", "Time")
                {
                    From = "time", ReadLead = Lead, Help = "24-hour hours:minutes, seconds optional, e.g. 14:05 or 14:05:30", Write = Write.Keep(),
                    Show = r => !Editing(r) ? Look.Hide : Look.Of(r["time"].Text("now.local")?.Split('T').ElementAtOrDefault(1)),
                },
                new ButtonRow(P + "manual.set", "Set this date and time")
                {
                    From = "time", ReadLead = Lead, Text = "Set", Tone = Tone.Info, Show = r => Editing(r) ? new Look() : Look.Hide, Write = SetClock,
                },
                new ButtonRow(P + "manual.cancel", "Leave the clock as it is")
                {
                    From = "time", ReadLead = Lead, Text = "Cancel", Show = r => Editing(r) ? new Look() : Look.Hide,
                    Write = new Write((p, _) => Task.FromResult(Answer.Now(p.Readings.ValueOf(P + "manual")))) { Clears = [P + "manual.date", P + "manual.time"] },
                }),
            new(null,
                new ButtonRow(P + "sync", "Synchronize your clock")
                {
                    From = "time", ReadLead = Lead, Text = "Sync now", SearchLabel = "Sync now", Keywords = "synchronize clock time server time.windows.com resync",
                    Show = r => new Look { Disabled = r["time"].Has("sync.reason"), Reason = r["time"].Text("sync.reason"), Help = LastSync(r["time"]) },
                    Write = Write.Elevated("time.syncNow", "sync the clock with the time server now", _ => new JsonObject()) with { AgainMs = [400] },
                }),
            new("Additional settings",
                new ToggleRow(P + "traySeconds", "Show seconds in the system tray clock")
                {
                    From = "time", ReadLead = Lead, Help = "Windows' own taskbar clock", Keywords = "seconds taskbar clock",
                    Show = r => new Look { Value = r["time"].Yes("tray.showSeconds.on"), Info = r["time"].Text("tray.showSeconds.info") },
                    Write = Change("systime.setTray", v => new JsonObject { ["key"] = "showSeconds", ["value"] = v.On }),
                },
                new StatusRow(P + "trayClock", "Show time and date in the system tray")
                {
                    From = "time", ReadLead = Lead, Keywords = "taskbar clock hide clock",
                    Show = r => new Look
                    {
                        Value = r["time"].Yes("tray.clockHidden.on") ? "Hidden by a policy" : "Not hidden by a policy",
                        Reason = r["time"].Text("tray.clockHidden.reason") ?? "Read only here: Windows 11 keeps this switch in a value it has never written on this PC, so where it lives is not measured yet and Mantle does not change it",
                    },
                },
                new StatusRow(P + "calendar", "Show additional calendars in the taskbar")
                {
                    Keywords = "lunar calendar chinese calendar",
                    Show = _ => new Look { Value = "Not read", Reason = "Read only here: Windows keeps this choice for its own taskbar calendar in a value not measured on this PC, so Mantle neither reads nor changes it yet" },
                }),
            new("Additional clocks", [.. Clock(1, "additional clocks world clock second time zone"), .. Clock(2, "additional clocks world clock another time zone")]),
            .. CalendarGroup.Groups,
        ],
    };

    static string? Problems(Reading t) => string.Join("; ", t.List("problems").Select(p => p.Text("")).Where(s => !string.IsNullOrEmpty(s))) is { Length: > 0 } s ? s : null;

    static Look Switch(Reading s, string help) => new() { Value = s.Yes("on"), Disabled = s.Has("reason"), Reason = s.Text("reason"), Help = help };

    static string AutoTimeHelp(Reading a)
    {
        if (!a.Yes("on")) return "Windows keeps the time you set";
        var servers = a.List("servers").Select(s => s.Text("")).Where(s => !string.IsNullOrEmpty(s)).ToArray();
        var state = a.Text("service.state");
        return (servers.Length > 0 ? "Windows syncs with " + string.Join(", ", servers) : "No time server is set")
            + (state == null ? "" : " · Windows Time service " + state + (state == "stopped" ? " (it starts itself when needed)" : ""));
    }

    static Look Zone(Readings r)
    {
        var z = r["time"].At("zone");
        var options = Zones(r, z.Text("key"), z.Text("name"));
        var minutes = (int)(z.Num("offsetMinutes") ?? 0);
        var why = r["zones"] is { Ok: false, IsWaiting: false } bad ? $"The time zones could not be read: {bad.Reason}"
            : z.Yes("writable") ? null : "Read only here: " + (z.Text("reason") ?? "the time zone cannot be changed");
        return new Look
        {
            Value = z.Value("key"), Options = options, Disabled = !z.Yes("writable") || options.Count == 0, Reason = why,
            Help = $"Now UTC{(minutes < 0 ? '−' : '+')}{Math.Abs(minutes) / 60:00}:{Math.Abs(minutes) % 60:00}" + (z.Yes("daylightNow") && z.Text("daylightName") is { Length: > 0 } d ? $" ({d})" : ""),
        };
    }

    /// Every zone Windows knows, with the PC's own first when the list has not got it.
    static IReadOnlyList<Option> Zones(Readings r, string? own, string? name)
    {
        var all = r["zones"].List("zones").Select(z => new Option(z.Value("zone"), z.Text("name") is { Length: > 0 } n ? n : z.Text("zone") ?? "")).ToList();
        if (!string.IsNullOrEmpty(own) && all.All(o => o.Value.Text != own)) all.Insert(0, new Option(own, string.IsNullOrEmpty(name) ? own : name));
        return all;
    }

    static string? LastSync(Reading t)
    {
        var parts = new List<string>();
        if (t.Text("autoTime.lastGood") is { Length: >= 16 } g) parts.Add("Last known good time " + g[..16].Replace('T', ' '));
        else if (t.Text("autoTime.lastGoodReason") is { Length: > 0 } why) parts.Add($"Last good time not known ({why})");
        if (t.Text("sync.server") is { Length: > 0 } s) parts.Add("Time server: " + s);
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    static Write Change(string verb, Func<Val, JsonObject> args) => Write.Verb(verb, args, r => r.Value("now")) with { AgainMs = [400] };

    // ---- the clock set by hand ----

    /// The press count at which Windows last refused the clock: that shuts the editor, and it stays shut once the refusal is gone.
    static readonly ConditionalWeakTable<Readings, StrongBox<double>> ShutAt = new();

    /// The editor is open from a press of Change (it counts them) until Set or Cancel has caught up with that count.
    static bool Editing(Readings r)
    {
        double At(string row) => r.ValueOf(P + row).Number ?? 0;
        var shut = ShutAt.GetValue(r, _ => new());
        if (r["time"].Has("clock.reason")) shut.Value = At("manual");
        return At("manual") > Math.Max(shut.Value, Math.Max(At("manual.set"), At("manual.cancel")));
    }

    [GeneratedRegex(@"^(\d{4})-(\d{1,2})-(\d{1,2})$")] private static partial Regex DateWords();
    [GeneratedRegex(@"^(\d{1,2}):(\d{2})(?::(\d{2}))?$")] private static partial Regex TimeWords();

    static Write SetClock
    {
        get
        {
            var set = Write.Elevated("time.setClock", "set this PC's date and time", (p, _) =>
            {
                var d = DateWords().Match(Typed(p, "manual.date")); var t = TimeWords().Match(Typed(p, "manual.time"));
                int N(Match m, int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0;
                return new JsonObject { ["year"] = N(d, 1), ["month"] = N(d, 2), ["day"] = N(d, 3), ["hour"] = N(t, 1), ["minute"] = N(t, 2), ["second"] = N(t, 3) };
            });
            return set with
            {
                Clears = [P + "manual.date", P + "manual.time"], AgainMs = [400],
                Run = async (p, v) =>
                {
                    if (!DateWords().IsMatch(Typed(p, "manual.date"))) return Answer.No("The date must look like 2026-09-28");
                    if (!TimeWords().IsMatch(Typed(p, "manual.time"))) return Answer.No("The time must look like 14:05 or 14:05:30");
                    var a = await set.Run(p, v).ConfigureAwait(true);
                    return a is { Ok: true, DryRun: false } ? a with { Value = p.Readings.ValueOf(P + "manual") } : a;
                },
            };
        }
    }
    static string Typed(PageRun p, string row) => (p.Readings.ValueOf(P + row).Text ?? "").Trim();

    // ---- the two extra clocks of Windows' taskbar ----

    static RowDef[] Clock(int slot, string words)
    {
        string id = P + "clock" + slot;
        Reading At(Readings r) => r["time"].List("extraClocks").FirstOrDefault(c => c.Num("slot") == slot) ?? r["time"].At("none");
        string? ZoneOf(Readings r) => At(r).Text("zone") is { Length: > 0 } z ? z : r["time"].Text("zone.key");
        // Windows takes a clock whole, so each change sends the other parts as they are
        Write Send(Func<Val, (string Key, Val To)> change) => Write.Verb("systime.setExtraClock", (p, v) =>
        {
            var c = At(p.Readings);
            var o = new JsonObject { ["slot"] = slot, ["on"] = c.Yes("on"), ["zone"] = ZoneOf(p.Readings), ["name"] = c.Text("name") ?? "" };
            var (key, to) = change(v);
            o[key] = to.Node;
            return o;
        }) with { AgainMs = [400] };
        var name = Send(v => ("name", (v.Text ?? "").Trim()));
        return
        [
            new ToggleRow(id, "Show additional clock " + slot)
            {
                From = "time", ReadLead = Lead, Help = "Windows shows it in its taskbar clock's pop-up and tooltip", SearchLabel = "Additional clock " + slot, Keywords = words,
                Show = r => new Look { Value = At(r).Yes("on"), Info = At(r).Text("info") }, Write = Send(v => ("on", v.On)),
            },
            new ChoiceRow(id + ".zone", "Time zone")
            {
                From = "time", ReadLead = Lead, Style = ChoiceStyle.Dropdown, Write = Send(v => ("zone", v)),
                Show = r =>
                {
                    var stored = At(r).Text("zone");
                    var options = Zones(r, ZoneOf(r), string.IsNullOrEmpty(stored) ? r["time"].Text("zone.name") : At(r).Text("zoneName"));
                    return new Look { Value = ZoneOf(r), Options = options, Disabled = options.Count == 0, Info = string.IsNullOrEmpty(stored) ? "No zone chosen yet: turning the clock on uses your own zone" : null };
                },
            },
            new TextRow(id + ".name", "Display name")
            {
                From = "time", ReadLead = Lead, Placeholder = "Clock " + slot, Show = r => Look.Of(At(r).Text("name") ?? ""),
                Write = name with { Run = (p, v) => (v.Text ?? "").Trim().Length > 15 ? Task.FromResult(Answer.No("Windows allows at most 15 characters")) : name.Run(p, v) },
            },
        ];
    }
}

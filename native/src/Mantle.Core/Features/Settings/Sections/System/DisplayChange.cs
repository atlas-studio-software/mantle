using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>A display change that goes back by itself unless it is kept. The SIDECAR holds the timer (the screen may be
/// black, the page closed); this only works out, from its events and from <c>sysdisplay.get</c>, what to show.</summary>
sealed record DisplayChange(DisplayChange.Step At, string Token = "", string? Kind = null, double LeftMs = 0, bool Kept = false, bool Failed = false, string? Why = null, string? Reason = null)
{
    public enum Step { None, Waiting, Ended, Gone }

    /// While a change waits, the rows that would start another one are locked with this line; the sidecar refuses a second one anyway.
    public const string Wait = "Keep or revert the display change above first";
    const double FullMs = 15000;

    public static string KindText(string? kind) => kind switch
    {
        "mode" => "resolution, refresh rate and orientation", "topology" => "display layout",
        "primary" => "main display", "arrange" => "display arrangement", _ => "display settings",
    };

    public static bool Locked(Readings r) => Of(r).At == Step.Waiting;

    /// Kept or reverted by the user, and it worked: the note goes away by itself.
    public static bool Fades(Readings r) => Of(r) is { At: Step.Ended, Failed: false, Why: "asked" };

    /// <summary>The newest word wins: an end that was pushed beats a <c>pending</c> read before it, and a change that is
    /// not in an answer is only gone when that read began after the change was known (<see cref="ReadDisplays"/>).</summary>
    public static DisplayChange Of(Readings r)
    {
        var e = r["change"];
        var d = r["display"];
        var held = d.At("pending");
        string? heldToken = held.Text("token"), said = e.Text("token");
        DisplayChange Held() => new(Step.Waiting, heldToken!, held.Text("kind"), held.Num("revertsInMs") ?? FullMs);
        switch (e.Text("what"))
        {
            case "kept" or "reverted":
                if (heldToken != null && heldToken != said) return Held();
                return new(Step.Ended, said ?? "", e.Text("kind"), Kept: e.Text("what") == "kept", Failed: e.No("ok"), Why: e.Text("why"), Reason: e.Text("reason"));
            case "pending" when d.Text("began") != said && heldToken != said:
                return new(Step.Waiting, said!, e.Text("kind"), e.Num("keepWithinMs") ?? FullMs);
        }
        return heldToken != null ? Held() : d.Text("began") is { } was ? new(Step.Gone, was, d.Text("beganKind")) : new(Step.None);
    }

    /// Only the three events this is about; anything else leaves the last one.
    public static Reading Fold(Reading old, Reading now) => now.Text("what") is "pending" or "kept" or "reverted" && now.Has("token") ? now : old;

    /// <summary>sysdisplay.get, with the change that was waiting when it was asked written in (<c>began</c>): an answer
    /// without it then means it has ended. A read that failed says nothing about it, so the countdown and its buttons stay.</summary>
    public static async Task<Reading> ReadDisplays(PageRun p)
    {
        var was = Of(p.Readings);
        var held = p.Readings["display"].At("pending").Body;
        var r = await p.Road.VerbAsync("sysdisplay.get", null, 10000).ConfigureAwait(true);
        if (was.At is not (Step.Waiting or Step.Gone) || (r.Ok && r.Body.ValueKind != JsonValueKind.Object)) return r;
        var o = r.Ok ? JsonNode.Parse(r.Body.GetRawText())!.AsObject() : new JsonObject();
        if (r.Ok || was.At == Step.Gone) { o["began"] = was.Token; o["beganKind"] = was.Kind; }
        else if (held.ValueKind == JsonValueKind.Object) o["pending"] = JsonNode.Parse(held.GetRawText());
        using var doc = JsonDocument.Parse(o.ToJsonString());
        return r with { Body = doc.RootElement.Clone() };
    }

    public static Look? Show(Readings r)
    {
        var c = Of(r);
        switch (c.At)
        {
            case Step.Waiting:
                return new Look { Label = "Keep these display settings?", Tone = Tone.Warn, Data = new PendingData(c.Token, c.LeftMs), Help = $"The new {KindText(c.Kind)} go back by themselves unless you keep them" };
            case Step.Gone:
                return new Look { Label = "Display change", Value = "No longer waiting", Tone = Tone.Info, Help = "",
                    Info = "It was kept or put back while this page was not listening. The values below are what Windows has now" };
            case Step.Ended when r["faded"].Num("n") >= 2: return Look.Hide;
            case Step.Ended when c.Kept:
                return new Look { Label = "Display change", Value = c.Failed ? "Not saved" : "Kept", Tone = c.Failed ? Tone.Warn : Tone.Ok, Help = $"The new {KindText(c.Kind)} stay",
                    Reason = c.Failed ? c.Reason ?? "saving it failed, and no reason came back" : null };
            case Step.Ended:
                return new Look { Label = "Display change", Value = c.Failed ? "Not put back" : "Put back", Tone = c.Failed ? Tone.Warn : Tone.Info, Help = $"The previous {KindText(c.Kind)}",
                    Reason = c.Failed ? c.Reason ?? "putting it back failed, and no reason came back" : null, Info = c.Failed ? null : Ended(c.Why) };
            default: return Look.Hide;
        }
    }

    static string Ended(string? why) => why switch
    {
        "timeout" => "It was not kept in time, so the previous settings are back",
        "asked" => "You chose Revert",
        "exit" => "Mantle closed before it was kept, so the previous settings are back",
        _ => $"Put back ({why ?? "no reason came back"})",
    };

    /// <summary>The 6 s a finished note stays: this asks nothing, it only counts its own turns while
    /// <see cref="Fades"/> (the first at once, the second 6 s later).</summary>
    public static Read Faded => new("faded", p => Task.FromResult(Count((p.Readings["faded"].Num("n") ?? 0) + 1))) { When = Fades, Pace = _ => TimeSpan.FromSeconds(6) };
    static Reading Count(double n)
    {
        using var doc = JsonDocument.Parse(new JsonObject { ["n"] = n }.ToJsonString());
        return Reading.Good(doc.RootElement);
    }

    /// Keep or revert. A test run never reaches the sidecar: no change can be waiting in one.
    public static Write Finish(string verb, string token, string did) => new(async (p, _) => p.Road.Test
        ? new Answer(true, $"test run: nothing was {did} (a test run never changes a display, so no change is waiting)") { DryRun = true }
        : AskedStep.Took(await p.Road.ChangeAsync(verb, new JsonObject { ["token"] = token }, 20000).ConfigureAwait(true))) { Reads = ["display"] };
}

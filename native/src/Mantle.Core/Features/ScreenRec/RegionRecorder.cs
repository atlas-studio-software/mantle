using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Screenshot;

namespace Mantle.Core.Features.ScreenRec;

/// <summary>What joins Win+Shift+S and screen recording (port of lib/features/_screenrec-hub.js), over their own commands and
/// events, so neither feature holds the other: the overlay's Record side for Screenshots, and "open the overlay with Record on"
/// for a recording that was asked for with nothing picked.
/// Everything here runs on the host thread. What it knows of the recorder is its last screenrec.view.</summary>
public sealed class RegionRecorder : IRegionRecorder, IDisposable
{
    public const string NotRunning = "Mantle's screen recorder is not running";
    /// Said when Screenshots is not there to be asked at all.
    public const string NoOverlay = "Win+Shift+S is not Mantle's right now (Screenshots is off in the tray), so there is no overlay to pick an area or a window in";

    readonly ICommandBus _bus;
    readonly Action<string> _log;
    readonly IDisposable _sub;
    string _show = "none";
    int _seq;

    public RegionRecorder(ICommandBus bus, IEvents events, Action<string> log)
    {
        _bus = bus;
        _log = log;
        _sub = events.Subscribe<JsonElement>(ScreenRecFeature.ViewEvent, View);
    }

    public bool Available { get; private set; }
    public string? Why { get; private set; } = NotRunning;
    public bool Active { get; private set; }
    public event Action? Changed;

    /// The view comes once a second while a recording runs; only a change of these three is news.
    void View(JsonElement v)
    {
        _show = ScreenRecCore.Str(v, "show") ?? "none";
        _seq = (int)ScreenRecCore.Num(v, "seq");
        bool active = ScreenRecCore.Obj(v, "active").ValueKind == JsonValueKind.True, can = ScreenRecCore.Obj(v, "available").ValueKind == JsonValueKind.True;
        string? why = can ? null : ScreenRecCore.Str(v, "why") ?? NotRunning;
        if (active == Active && can == Available && why == Why) return;
        (Active, Available, Why) = (active, can, why);
        Changed?.Invoke();
    }

    /// <summary>The overlay's words for a selection, as screenrec.start takes them. Only a window has a window handle.</summary>
    public static JsonObject Ask(PickResult r)
    {
        string kind = r.Kind switch { "window" => "window", "desktop" or "monitor" => "screen", _ => "region" };
        var o = new JsonObject {
            ["kind"] = kind, ["via"] = "Win+Shift+S (" + r.Kind + ")",
            ["rect"] = new JsonObject { ["x"] = r.Rect.X, ["y"] = r.Rect.Y, ["w"] = r.Rect.W, ["h"] = r.Rect.H },
        };
        if (kind == "window" && r.Hwnd != 0) o["hwnd"] = r.Hwnd.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return o;
    }

    public async ValueTask<string?> StartAsync(PickResult region)
    {
        int before = _seq;
        CommandResult r = await _bus.CallAsync("screenrec.start", Ask(region), "screenshot").ConfigureAwait(true);
        if (r.Ok) return null;
        // One card per refusal: the recorder has put its own ("Not recording") up, or he stopped it himself before it began.
        if (r.Error == ScreenRecEngine.StoppedEarly || (_show == "card" && _seq != before)) {
            _log($"the recording from Win+Shift+S did not start and the recorder said so itself ({r.Error})");
            return null;
        }
        return r.Error ?? "it did not say why";
    }

    public async ValueTask<string?> StopAsync(string why)
    {
        CommandResult r = await _bus.CallAsync("screenrec.stop", null, "screenshot").ConfigureAwait(true);
        if (r.Ok) return null;
        _log($"the recording did not stop ({why}): {r.Error}");
        return Active ? r.Error ?? "it did not say why" : null;   // over by itself meanwhile: its own card says how it went
    }

    /// <summary>Open Win+Shift+S's overlay with Record on. Null = it is open; else why not.</summary>
    public static async Task<string?> PickAsync(ICommandBus bus)
    {
        const string start = Shot.Feature + "." + Shot.StartCmd;
        if (!bus.Has(start)) return NoOverlay;
        CommandResult r = await bus.CallAsync(start, new JsonObject { ["record"] = true }, "screenrec").ConfigureAwait(true);
        return r.Ok ? null : r.Error ?? "the overlay did not say whether it opened";
    }

    public void Dispose() => _sub.Dispose();
}

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Screenshot;

namespace Mantle.App.Surfaces.Screenshot;

// --test only. Each surface.show runs the next step of MANTLE_TEST_SHOTCARD, a JSON list, so a UI test sees every state
// without a real capture:
//   {"capture":{"x":..,"y":..,"w":..,"h":..,"mode":"rect"}}   the whole real road: screenshot.start makes its made-up
//        picture (never the screen in --test), this answers the frame with screenshot.commit, and the feature sends the card
//   {"card":{"kind":"note","title":".."}}    only the drawing: the feature holds no such card and refuses its buttons
//   {"clear":true}    the card is put away the way screenshot.cardClear does it
// "theme":"dark"|"light" in a step changes the theme first.
internal sealed partial class ShotCardSurface
{
    JsonArray? _steps;
    int _step, _drawn;
    JsonObject? _cut;
    bool _known;

    void TestCreate()
    {
        var raw = Environment.GetEnvironmentVariable("MANTLE_TEST_SHOTCARD");
        if (string.IsNullOrWhiteSpace(raw)) return;
        try { _steps = JsonNode.Parse(raw) as JsonArray; } catch (JsonException) { }
        if (_steps == null) { _ctx.Log.Line("MANTLE_TEST_SHOTCARD is not a JSON list"); return; }
        _knownSub = _ctx.On<ShotNeedSurface>(Shot.StateEvent, s => _known = s.Surface);
        _frameSub = _ctx.On<ShotFrame>(Shot.FrameEvent, async f =>
        {
            if (_cut is not { } cut) return;
            _cut = null;
            var a = (JsonObject)cut.DeepClone();
            a["seq"] = f.Seq; a["grab"] = f.Grab; a["via"] = "key"; a["kind"] = "area"; a["record"] = false; a["monitor"] = 0;
            a["mode"] ??= Shot.Rect;
            await Tell(Shot.CommitCmd, a);
        });
    }

    async void TestStep(string why)
    {
        if (_steps == null || _step >= _steps.Count) { _ctx.Log.Line($"show ({why}): no MANTLE_TEST_SHOTCARD step {_step + 1} to run"); return; }
        var step = _steps[_step++] as JsonObject ?? new JsonObject();
        _ctx.Log.Line($"test step {_step}");
        if (step["theme"]?.GetValue<string>() is { } th) SetTheme(th == "dark");
        if (step["card"] is JsonObject card) OnCard(Drawn(card));
        if (step["clear"] != null && _card != null) Gone("a test step cleared it");
        if (step["capture"] is JsonObject cap)
        {
            // the feature takes no capture until the overlay has told it its windows; without an overlay this step says so for it
            for (int i = 0; i < 50 && !_known; i++) await System.Threading.Tasks.Task.Delay(100);
            if (!_known)
            {
                _ctx.Log.Line("test step: no overlay said it is there in 5 s, so this step says so for it");
                await Tell(Shot.SurfaceCmd, new JsonObject { ["ok"] = true });
            }
            _cut = cap;
            var r = await _ctx.CallAsync("screenshot." + Shot.StartCmd, new JsonObject());
            if (!r.Ok) { _cut = null; _ctx.Log.Line("test step: screenshot.start failed: " + r.Error); }
        }
    }

    ShotCard Drawn(JsonObject o)
    {
        string? S(string k) => o[k]?.GetValue<string>();
        bool B(string k) => o[k]?.GetValue<bool>() ?? false;
        int I(string k, int or) => o[k] is { } n ? (int)n.GetValue<double>() : or;
        return new ShotCard(900000 + ++_drawn, S("kind") ?? "note", S("title") ?? "Screenshot not copied", S("preview"), S("status"), S("warn"),
            B("canSave"), S("saveLabel") ?? "Save", B("saved"), S("fileName"), I("w", 0), I("h", 0), Array.Empty<ShotPiece>(), I("life", 60000));
    }
}

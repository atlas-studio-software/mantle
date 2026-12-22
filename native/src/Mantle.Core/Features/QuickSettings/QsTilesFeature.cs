using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Mantle.Core.Features.QuickSettings;

/// <summary>
/// The switch and the memory behind quick settings' own tiles (lib/features/qstiles.js as a feature): the tray's
/// "Quick settings tiles" switch, the saved Focus record, and putting Do not disturb back when Mantle quits. The tiles
/// themselves are <see cref="QsService"/>'s; the app hands it over with <see cref="Attach"/>, before or after this feature is up.
/// </summary>
[Feature("qstiles", "Quick settings tiles (Do not disturb, Airplane mode, Focus)", true)]
public sealed class QsTilesFeature : IFeature
{
    static QsService? s_service;
    static QsTilesFeature? s_running;

    /// The app's own service (host thread).
    public static void Attach(QsService service)
    {
        s_service = service;
        s_running?.Bind(service);
    }

    readonly QsService? _given;
    IFeatureContext? _ctx;
    QsService? _bound;

    public QsTilesFeature() { }
    public QsTilesFeature(QsService service) { _given = service; }

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        ctx.OnEnabled(_ => _bound?.TilesChanged());
        if (_given != null) Bind(_given);
        else {
            s_running = this;
            if (s_service != null) Bind(s_service);
        }
        ctx.Health(true, "Quick settings has Do not disturb, Airplane mode and Focus");
        return ValueTask.CompletedTask;
    }

    void Bind(QsService qs)
    {
        if (_ctx is not { } ctx) return;
        _bound = qs;
        JsonObject? saved = ctx.Settings.TryGet("focus", out var f) && f.ValueKind == JsonValueKind.Object ? JsonNode.Parse(f.GetRawText()) as JsonObject : null;
        qs.AttachTiles(() => ctx.Enabled, saved, async rec => {
            var w = await ctx.Settings.SetAsync("focus", rec).ConfigureAwait(true);
            return w.Ok ? null : w.Reason ?? "no reason given";
        });
    }

    public async ValueTask StopAsync(FeatureStop stop)
    {
        if (ReferenceEquals(s_running, this)) s_running = null;
        if (_bound is { } qs) { _bound = null; await qs.StopTilesAsync(stop.Reason).ConfigureAwait(true); }
    }
}

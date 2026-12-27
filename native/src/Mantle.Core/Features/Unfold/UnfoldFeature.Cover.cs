using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Unfold;

// The screen cover's provider, and the test-run-only command.
public sealed partial class UnfoldFeature
{
    const string Beaten = "it was revealed before it sat blurred (any key or mouse input reveals it)";

    Task<CoverAnswer>? _covering, _revealing;
    string? _by;
    bool _realInput;

    public bool Covered => _phase is Phase.Covering or Phase.Covered;
    public string? By => _by;

    /* ---- the cover ---- */

    public Task<CoverAnswer> CoverAsync(string? from)
    {
        if (_stopped) return Task.FromResult(CoverAnswer.No("the screen cover is stopped"));
        if (_phase == Phase.Covered) return Task.FromResult(new CoverAnswer(true, Already: true));
        if (_phase == Phase.Covering && _covering is { } same) return same;
        if (_phase == Phase.Armed) return Task.FromResult(CoverAnswer.No("the screen is off or locked, so there is nothing to cover"));
        if (IsPlaying) EndPlay(null, new UnfoldPlay(_armedWhy ?? "unlock") { FinishedBy = "a cover", Displays = _stage.Windows.Ready.Count });
        if (_phase == Phase.Revealing) DropCover("covered again");
        _phase = Phase.Covering; _by = from; _covers++;
        Note($"cover by {from ?? "someone"}");
        _cover.Notify();
        return _covering = CoverNowAsync(++_token);
    }

    async Task<CoverAnswer> CoverNowAsync(int token)
    {
        try
        {
            var displays = _stage.Windows.Ready;
            if (displays.Count == 0)
            {
                Safely(_stage.Windows.SyncAsync());
                DropCover("no overlay window");
                return CoverAnswer.No("the screen cover has no window to show (the overlay is being made again)");
            }
            var shots = await _camera.TakeAsync(displays).ConfigureAwait(true);
            if (_token != token) { shots.Dispose(); return CoverAnswer.No(Beaten); }
            if (shots.Of.Count == 0)
            {
                DropCover("no picture");
                string why = shots.Why.FirstOrDefault() ?? "no picture of the screen came";
                _ctx.Log($"the screen cover was not shown: {why}");
                return CoverAnswer.No($"the screen could not be covered: {why}");
            }
            _shots = shots;
            Safely(WatchInputAsync("cover", UnfoldTimes.LivePoll, UnfoldTimes.CoverMax));
            After("coverMax", UnfoldTimes.CoverMax, () =>
            {
                _ctx.Log("the screen cover was up for 15 minutes and was revealed");
                Safely(RevealAsync("timeout"));
            });

            // The windows start as the picture itself, so it is given before they show. One without a picture stays away.
            var with = displays.Where(d => shots.Of.ContainsKey(d.Id)).ToArray();
            var told = _stage.AskAsync(with, d => new UnfoldOrder(UnfoldOp.Cover, shots.Of[d.Id], Reduced()), UnfoldTokens.FoldMs + UnfoldTimes.PlayPad);
            string? problem = await _stage.ShowAsync(UnfoldTimes.CoverMax + UnfoldTokens.RevealMs + UnfoldTimes.RevealPad + UnfoldTimes.FusePad).ConfigureAwait(true);
            if (problem != null) _ctx.Log($"the screen cover may not be on top: {problem}");
            var replies = await told.ConfigureAwait(true);
            if (_token != token) return CoverAnswer.No(Beaten);

            var ok = replies.Where(r => r.Ok).Select(r => r.Answer!).ToList();
            if (ok.Count == 0)
            {
                DropCover("the windows failed");
                return CoverAnswer.No($"the screen could not be covered: {replies.FirstOrDefault(r => r.Answer?.Error != null)?.Answer!.Error ?? "the overlay did not answer"}");
            }
            _phase = Phase.Covered;
            var simpler = ok.FirstOrDefault(a => a.Fallback != null) ?? ok[0];
            if (!Reduced()) Drawn(simpler.Technique, simpler.Fallback);
            int not = displays.Count - ok.Count;
            return new CoverAnswer(true, Partial: not > 0 ? $"{not} of {displays.Count} displays could not be covered" : null);
        }
        catch (Exception e) when (_token == token)
        {
            DropCover("the cover failed");
            return CoverAnswer.No($"the screen cover failed: {PlatformWords.Why(e)}");
        }
    }

    public Task<CoverAnswer> RevealAsync(string? from)
    {
        if (_phase == Phase.Revealing && _revealing is { } same) return same;
        if (!Covered) return Task.FromResult(new CoverAnswer(true, Already: true));
        Cancel("coverMax"); StopInput();
        int token = ++_token;
        _phase = Phase.Revealing;
        Note($"reveal by {from ?? "someone"}");
        _stage.Keep(UnfoldTokens.RevealMs + UnfoldTimes.RevealPad + UnfoldTimes.FusePad);
        _cover.Notify();
        return _revealing = RevealNowAsync(token);
    }

    async Task<CoverAnswer> RevealNowAsync(int token)
    {
        bool reduced = Reduced();
        var replies = await _stage.AskAsync(_stage.Windows.Ready, _ => new UnfoldOrder(UnfoldOp.Reveal, null, reduced), UnfoldTokens.RevealMs + UnfoldTimes.RevealPad).ConfigureAwait(true);
        if (_token == token)
        {
            _token++;
            _phase = Phase.Idle; _by = null;
            HideAndPark();
        }
        return new CoverAnswer(true, Note: replies.Any(r => r.Late) ? "the overlay did not answer in time and was hidden" : null);
    }

    void DropCover(string why)
    {
        if (!IsCover) return;
        Cancel("coverMax"); StopInput();
        _token++;
        _phase = Phase.Idle; _by = null;
        HideAndPark();
        Note($"cover dropped: {why}");
        _cover.Notify();
    }

    /* ---- the test run's own command ---- */

    /// <c>unfold.test {op, event, value}</c>: only in a test run, for the UI tests.
    async Task<CommandResult> TestAsync(CommandCall call)
    {
        string op = Str(call.Args, "op") ?? "", ev = Str(call.Args, "event") ?? "";
        switch (op)
        {
            case "state": return CommandResult.Success(Status());
            case "realInput": _realInput = MaxFold.MaxFoldWords.Is(call.Args, "value", true); return CommandResult.Success(Status());
            case "strips": _camera.Forced = Num(call.Args, "value"); return CommandResult.Success(Status());
            case "cover": return Said(await _cover.CoverAsync(Str(call.Args, "from") ?? "test").ConfigureAwait(true));
            case "reveal": return Said(await _cover.RevealAsync(Str(call.Args, "from") ?? "test").ConfigureAwait(true));
            case "fire":
                string? body = ev switch
                {
                    "lock" or "unlock" => "",
                    "displayOff" => "{\"what\":\"display\",\"state\":\"off\"}",
                    "displayOn" => "{\"what\":\"display\",\"state\":\"on\"}",
                    "lidOpen" => "{\"what\":\"lid\",\"open\":true}",
                    "lidClose" => "{\"what\":\"lid\",\"open\":false}",
                    "suspend" or "resume" => $"{{\"what\":\"{ev}\"}}",
                    "input" => $"{{\"what\":\"input\",\"token\":{_inputToken}}}",
                    _ => null,
                };
                if (body == null) return CommandResult.Fail($"unknown event {ev}");
                if (body.Length == 0) OnSession(ev == "lock"); else OnPlatform(JsonDocument.Parse(body).RootElement.Clone());
                return CommandResult.Success(Status());
            default: return CommandResult.Fail($"unknown test op {op}");
        }
    }

    static CommandResult Said(CoverAnswer a) => CommandResult.Success(JsonSerializer.SerializeToElement(a, CoverJson.Default.CoverAnswer));
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
[System.Text.Json.Serialization.JsonSerializable(typeof(CoverAnswer))]
sealed partial class CoverJson : System.Text.Json.Serialization.JsonSerializerContext { }

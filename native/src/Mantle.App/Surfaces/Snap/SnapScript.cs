using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Snap;

namespace Mantle.App.Surfaces.Snap;

/// <summary>
/// The UI tests' own snap keys, in a visible <c>--test</c> run only: a test run holds no keyboard shortcut, so the windows
/// the test made and the chord to press come from the file MANTLE_TEST_SNAP names. Each time its text changes it is given
/// to <c>snap.lab</c> (which can touch no other window), and the answer, without a window title, goes to the same name
/// with <c>.out</c> added. A text with <c>start</c> in it asks for one of the test's own windows instead
/// (<see cref="SnapStandIns"/>): the sidecar of a test run moves only windows Mantle started.
/// </summary>
internal static class SnapScript
{
    const int EveryMs = 60;

    public static void Watch(string? file, HostClock clock, ICommandBus bus, Action<string> log)
    {
        if (string.IsNullOrEmpty(file)) return;
        string played = "";
        log("snap: this visible test run takes its keys from the script file its test names");
        Next();

        void Next() => clock.Later(TimeSpan.FromMilliseconds(EveryMs), Read);

        async void Read()
        {
            try
            {
                string text = File.Exists(file) ? File.ReadAllText(file) : "";
                if (text.Length > 0 && text != played && JsonNode.Parse(text) is JsonObject o)
                {
                    if (o["start"] is JsonObject ask) { played = text; await Start(ask); }   // once, whatever comes of it
                    else await Lab(o, text);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }   // half written: read again
            Next();
        }

        async Task Lab(JsonObject o, string text)
        {
            var r = await bus.CallAsync("snap.lab", o, "a UI test").ConfigureAwait(true);
            if (r.Ok) played = text;                                       // not ok = the feature is not up yet: asked again
            File.WriteAllText(file + ".out", r.Ok ? r.Result.GetRawText() : new JsonObject { ["ok"] = false, ["reason"] = r.Error }.ToJsonString());
        }

        async Task Start(JsonObject ask)
        {
            var made = await SnapStandIns.StartAsync(Host.Args.Test && !Host.Quiet, ask, log).ConfigureAwait(true);
            var answer = made.Why is { } why
                ? new JsonObject { ["ok"] = false, ["reason"] = why }
                : new JsonObject { ["ok"] = true, ["pid"] = made.Pid, ["hwnd"] = made.Hwnd };
            File.WriteAllText(file + ".out", answer.ToJsonString());
        }
    }
}

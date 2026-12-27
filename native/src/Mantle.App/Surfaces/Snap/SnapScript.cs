using System;
using System.IO;
using System.Text.Json.Nodes;
using Mantle.Core.Commands;
using Mantle.Core.Features;

namespace Mantle.App.Surfaces.Snap;

/// <summary>
/// The UI tests' own snap keys, in a visible <c>--test</c> run only: a test run holds no keyboard shortcut, so the windows
/// the test made and the chord to press come from the file MANTLE_TEST_SNAP names. Each time its text changes it is given
/// to <c>snap.lab</c> (which can touch no other window), and the answer, without a window title, goes to the same name
/// with <c>.out</c> added.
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
                    var r = await bus.CallAsync("snap.lab", o, "a UI test").ConfigureAwait(true);
                    if (r.Ok) played = text;                               // not ok = the feature is not up yet: asked again
                    File.WriteAllText(file + ".out", r.Ok ? r.Result.GetRawText() : new JsonObject { ["ok"] = false, ["reason"] = r.Error }.ToJsonString());
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }   // half written: read again
            Next();
        }
    }
}

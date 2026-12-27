using System;
using System.IO;
using System.Text.Json.Nodes;
using Mantle.Core.Commands;
using Mantle.Core.Features;

namespace Mantle.App.Features.Unfold;

/// <summary>
/// The UI tests' own lock and wake, in a visible <c>--test</c> run only: no test locks a PC or turns a screen off, so the
/// signal comes from the file MANTLE_TEST_UNFOLD names. Each time its text changes it is given to <c>unfold.test</c>, and
/// the answer (counts and words, never a picture) goes to the same name with <c>.out</c> added. <c>{op:'tech', tech:'gpu' |
/// 'software' | 'fade' | null}</c> is not a signal: it says how the next one is drawn (UNF-065).
/// </summary>
internal static class UnfoldScript
{
    const int EveryMs = 40;

    public static void Watch(string? file, HostClock clock, ICommandBus bus, Action<string> log)
    {
        if (string.IsNullOrEmpty(file)) return;
        string played = "";
        log("unfold: this visible test run takes its signals from the script file its test names");
        Next();

        void Next() => clock.Later(TimeSpan.FromMilliseconds(EveryMs), Read);

        async void Read()
        {
            try
            {
                string text = File.Exists(file) ? File.ReadAllText(file) : "";
                if (text.Length > 0 && text != played && JsonNode.Parse(text) is JsonObject o)
                {
                    if ((string?)o["op"] == "tech")
                    {
                        GpuDrawing.Only = (string?)o["tech"];
                        played = text;
                        File.WriteAllText(file + ".out", new JsonObject { ["ok"] = true, ["n"] = o["n"]?.DeepClone() }.ToJsonString());
                        Next();
                        return;
                    }
                    var r = await bus.CallAsync("unfold.test", o, "a UI test").ConfigureAwait(true);
                    if (r.Ok) played = text;                               // not ok = the feature is not up yet: asked again
                    var said = new JsonObject { ["ok"] = r.Ok, ["n"] = o["n"]?.DeepClone(), ["reason"] = r.Error, ["result"] = r.Ok ? JsonNode.Parse(r.Result.GetRawText()) : null };
                    File.WriteAllText(file + ".out", said.ToJsonString());
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }   // half written: read again
            Next();
        }
    }
}

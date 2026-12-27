using System;
using System.IO;
using System.Text.Json.Nodes;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Spotify;

/// <summary>
/// The one function that runs INSIDE Spotify's page. It is Electron's own PAGE(), cut out of the embedded
/// lib/features/_spotify-app.js, so the two shells can never send different code; it is never retyped here.
/// Each call is PAGE's source plus two JSON values: nothing the user typed is ever part of the code.
/// </summary>
public static class SpotifyPage
{
    public const string Resource = "Mantle.Core.Spotify._spotify-app.js";
    const string Head = "async function PAGE(op, arg) {";

    static readonly Lazy<string> Src = new(() =>
    {
        using var s = typeof(SpotifyPage).Assembly.GetManifestResourceStream(Resource) ?? throw new SaidException("the Spotify page script is missing from this build");
        using var r = new StreamReader(s);
        return Slice(r.ReadToEnd());
    });

    /// PAGE's source, line feeds only.
    public static string Source => Src.Value;

    /// The function from its head to the first closing brace in column one.
    public static string Slice(string module)
    {
        var t = module.Replace("\r\n", "\n");
        int a = t.IndexOf("\n" + Head, StringComparison.Ordinal);
        int b = a < 0 ? -1 : t.IndexOf("\n}\n", a + 1, StringComparison.Ordinal);
        if (b < 0) throw new SaidException("the Spotify page script was not found in _spotify-app.js");
        return t.Substring(a + 1, b + 2 - (a + 1));
    }

    /// What is sent to Spotify for one operation.
    public static string Expression(string op, JsonNode? arg) =>
        "(" + Source + ")(" + JsonValue.Create(op).ToJsonString() + "," + (arg?.ToJsonString() ?? "{}") + ")";
}

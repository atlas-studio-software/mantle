using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.MaxFold;

/// <summary>The maximize fold's words. A reason is free text from another process, so only the sidecar's own phrases are ever logged: a window's name must never reach the log.</summary>
public static class MaxFoldWords
{
    public const string Old = "the sidecar is older than this feature (rebuild it)";
    public const string NotSwitchedOn = "the sidecar did not switch it on";
    public const string PutBack = "put back the window animation Mantle had switched off before it stopped unexpectedly";

    static readonly string[] Reasons =
    {
        "switched off", "a test run only animates its own test windows", "one of Mantle's own windows",
        "a full-screen app or game is running", "the window is full screen", "a tool window", "the window is being dragged",
        "too small to animate", "the window is hidden or on another desktop", "the app hides itself from screen capture",
        "the window is invisible", "Windows animates this restore itself", "Windows animates this one",
        "the window changed before the unfold could start",
    };

    public static string CleanReason(string? r)
    {
        string s = (r ?? "").Trim();
        return Reasons.Contains(s, StringComparer.Ordinal) || Regex.IsMatch(s, @"^Windows would not let Mantle draw the window \(0x[0-9A-Fa-f]{1,8}\)\z")
            ? s : "another reason";
    }

    public static string CleanAction(string? a) => a is "maximize" or "restore" ? a : "a change";

    public static bool IsOld(string? error) =>
        Regex.IsMatch(error ?? "", "unknown command|unknown cmd|no such command", RegexOptions.IgnoreCase);

    static string Num(JsonElement e, string key, int digits = 1)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.Number) return "?";
        double f = Math.Pow(10, digits);
        return (Math.Floor(v.GetDouble() * f + .5) / f).ToString(CultureInfo.InvariantCulture);
    }

    internal static string? Str(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static bool Is(JsonElement e, string key, bool value) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == (value ? JsonValueKind.True : JsonValueKind.False);

    /// A finished play as one line of numbers. Only these fields are read.
    public static string DoneLine(JsonElement e) =>
        $"done: {CleanAction(Str(e, "action"))}, first frame {Num(e, "firstFrameMs")} ms, {Num(e, "frames", 0)} frames," +
        $" worst gap {Num(e, "gapMaxMs")} ms, missed {Num(e, "missedDelta", 0)}{(Is(e, "cancelled", true) ? ", cancelled" : "")}{(Is(e, "endedSharp", false) ? ", did not end sharp" : "")}";
}

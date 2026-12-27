using System;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

/// <summary>Joining a network (lib/features/_settings-sections/internet.js wifiConnect): the checks before anything is sent, then
/// one <c>wlan</c> call. The password is in the call's arguments only while it is sent; no line, error or row ever holds it.</summary>
public static class WifiJoin
{
    public sealed record Ask(string? Ssid, string? Hex)
    {
        public bool Hidden { get; init; }
        public string? Security { get; init; }
        public bool Auto { get; init; } = true;
    }

    static bool IsHex(string? s)
    {
        if (s is not { Length: >= 2 and <= 64 }) return false;
        foreach (var c in s) if (!char.IsAsciiHexDigit(c)) return false;
        return true;
    }

    /// Why this cannot be sent, in Electron's words, or null.
    public static string? Refusal(Ask a, string? password)
    {
        var ssid = string.IsNullOrEmpty(a.Ssid) ? null : a.Ssid;
        if (ssid == null && !IsHex(a.Hex)) return "which network? (its name)";
        if (ssid != null && Encoding.UTF8.GetByteCount(ssid) > 32) return "a network name is at most 32 bytes";
        if (a.Hidden)
        {
            if (ssid == null) return "a hidden network needs its exact name";
            if (a.Security is not ("open" or "wpa" or "wpa2" or "wpa3")) return "choose the hidden network's security (open, WPA2 or WPA3)";
            if (a.Security != "open" && string.IsNullOrEmpty(password)) return "type the hidden network's password";
            if (a.Security == "open" && !string.IsNullOrEmpty(password)) return "an open network takes no password";
        }
        return !string.IsNullOrEmpty(password) && password.Length is < 8 or > 64 ? "a Wi-Fi password is 8 to 63 characters (or 64 hex digits)" : null;
    }

    public static async Task<Answer> SendAsync(ISettingsRoad road, Ask a, string? password)
    {
        if (Refusal(a, password) is { } no) return Answer.No(no);
        if (road.Test)   // the sidecar's wlan has no dry run: a test must never reach it
            return await NetworkParts.Dry($"join {(a.Hidden ? "the hidden network" : "this network")}{(a.Auto ? " and connect to it automatically from now on" : "")}").ConfigureAwait(true);
        var args = new JsonObject { ["op"] = "connect", ["auto"] = a.Auto };
        if (IsHex(a.Hex) && !a.Hidden) args["hex"] = a.Hex; else args["ssid"] = a.Ssid;
        if (a.Hidden) { args["hidden"] = true; args["security"] = a.Security; }
        if (!string.IsNullOrEmpty(password)) args["password"] = password;
        try
        {
            var r = await road.ChangeAsync("wlan", args, 45000).ConfigureAwait(true);
            return r.Ok ? Answer.Done : Answer.No(Clean(r.Reason, password));
        }
        finally { args.Remove("password"); }
    }

    /// The sidecar never quotes a password; if a reason ever did, it would stop here.
    static string Clean(string? why, string? password)
        => string.IsNullOrEmpty(why) ? Words.NoReason : string.IsNullOrEmpty(password) ? why : why.Replace(password, "(the password)", StringComparison.Ordinal);

    public static Task<Answer> LeaveAsync(ISettingsRoad road)
        => road.Test ? NetworkParts.Dry("disconnect Wi-Fi from this network") : Leave(road);
    static async Task<Answer> Leave(ISettingsRoad road)
    {
        var r = await road.ChangeAsync("wlan", new JsonObject { ["op"] = "disconnect" }, 15000).ConfigureAwait(true);
        return r.Ok ? Answer.Done : Answer.No(r.Reason ?? Words.NoReason);
    }
}

using Mantle.Core.Platform;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;

namespace Mantle.Core.Features.Settings;

/// <summary>settings.about and settings.openLogs (settings.js:762-789): which build this is, how long it has run, and its log
/// folder. Native: .NET, WinUI and Windows in place of Electron, Chromium and Node.</summary>
public sealed partial class SettingsFeature
{
    public const string NoCommit = "this build carries no commit";
    public const string NoLogFile = "this version of Mantle does not say where its log file is yet";

    /// What <c>settings.about</c> says that does not change while Mantle runs; made once, on the first ask.
    internal sealed record Build(string? Version, string? Commit, string DotNet, string? WinUi, string Windows, long StartedAt)
    {
        internal static Build Now()
        {
            var (version, commit) = Split((Assembly.GetEntryAssembly() ?? typeof(SettingsFeature).Assembly).GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
            using var me = Process.GetCurrentProcess();
            return new(version, commit, RuntimeInformation.FrameworkDescription.Replace(".NET ", "", StringComparison.Ordinal), LoadedWinUi(),
                Environment.OSVersion.Version.ToString(3), new DateTimeOffset(me.StartTime).ToUnixTimeMilliseconds());
        }

        /// "0.1.1+21c3e905..." is the version, then the commit it was built from.
        internal static (string? Version, string? Commit) Split(string? said)
        {
            if (string.IsNullOrWhiteSpace(said)) return (null, null);
            var at = said.IndexOf('+');
            var commit = at < 0 ? "" : said[(at + 1)..];
            return (at < 0 ? said : said[..at], commit.Length is >= 7 and <= 40 && commit.All(char.IsAsciiHexDigit) ? commit : null);
        }

        static string? LoadedWinUi() => AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Microsoft.WinUI")?.GetName().Version?.ToString();
    }

    Build? _build;

    CommandResult About()
    {
        var b = _build ??= Build.Now();
        var log = _h.LogFile;
        var (glass, glassReason) = GlassOf(_h.Glass?.Invoke());
        return CommandResult.Success(El(new JsonObject
        {
            ["ok"] = true, ["version"] = b.Version, ["commit"] = b.Commit, ["commitReason"] = b.Commit == null ? NoCommit : null,
            ["startedAt"] = b.StartedAt, ["uptimeMs"] = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - b.StartedAt),
            ["mode"] = _ctx.Flags.Test ? "test" : "live",
            ["logFile"] = log, ["logDir"] = log != null ? Path.GetDirectoryName(log) : null, ["logReason"] = log == null ? NoLogFile : null,
            ["dotnet"] = b.DotNet, ["winui"] = b.WinUi, ["windows"] = b.Windows,
            ["glass"] = glass, ["glassReason"] = glassReason,
            ["welcome"] = true,   // welcome.show (WelcomeCommands)
        }));
    }

    /// <summary>The window's glass in its own words ("frost light", "fallback: why", "not shown yet") as frost, solid (with why) or
    /// waiting; null = nobody said. The why drops what is in brackets or after a colon: a file's path or an error's own text.</summary>
    internal static (string? Glass, string? Reason) GlassOf(string? state)
    {
        const string Fell = "fallback: ";
        if (string.IsNullOrEmpty(state)) return (null, null);
        if (state.StartsWith("frost", StringComparison.Ordinal)) return ("frost", null);
        if (!state.StartsWith(Fell, StringComparison.Ordinal)) return ("waiting", null);
        var why = state[Fell.Length..];
        int cut = why.IndexOfAny(['(', ':']);
        why = (cut < 0 ? why : why[..cut]).Trim()
            .Replace("the desktop still", "the copy of your wallpaper", StringComparison.Ordinal)
            .Replace("the frosted still", "the blurred copy of your wallpaper", StringComparison.Ordinal)
            .Replace("no desktop still", "there is no copy of your wallpaper yet", StringComparison.Ordinal);
        return ("solid", why.Length == 0 ? "Mantle gave no reason" : why);
    }

    async ValueTask<CommandResult> OpenLogsAsync()
    {
        if (_h.LogFile is not { } log || Path.GetDirectoryName(log) is not { Length: > 0 } dir) return Plain(false, NoLogFile);
        if (_ctx.Flags.Test) return Dry("opened the log folder");
        var why = await (_h.OpenFolder ?? ShellFolder)(dir).ConfigureAwait(true);
        return Plain(why == null, why == null ? null : $"Windows would not open the log folder ({why})");
    }

    /// Off the host thread: Windows can take a while to open a folder.
    static Task<string?> ShellFolder(string dir) => Task.Run<string?>(() =>
    {
        if (!Directory.Exists(dir)) return "it is not there";
        try { using var _ = Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true }); return null; }
        catch (Exception e) { return PlatformWords.Why(e); }
    });
}

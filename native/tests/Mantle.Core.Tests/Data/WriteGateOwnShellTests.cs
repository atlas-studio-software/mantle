using System;
using System.Diagnostics;
using System.IO;
using Mantle.Core.Data;
using Mantle.Core.Safety;
using Xunit;

namespace Mantle.Core.Tests.Data;

/// <summary>
/// r19 item 2: the write gate of a LIVE native whose own sidecar owns shell-state.json writes the user's files; a live
/// session owned by a helper from another folder (Electron's sidecar) still keeps every one of them for Electron. The
/// five files are the ones a live native was refused in the owner's log (2026-11-26/27).
/// </summary>
public sealed class WriteGateOwnShellTests
{
    static readonly string[] Refused = {
        "notif-banners.json", "notifications-seen.json", "supervisor-main.json", "token.bin", "ping-tests.json",
    };

    [Fact]
    public void A_live_native_with_its_own_sidecar_writes_the_five_files_and_an_electron_session_still_keeps_them()
    {
        string appData = Path.Combine(Path.GetTempPath(), "mantle-gate-own-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(appData);
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c ping -n 30 127.0.0.1 >nul")
            { UseShellExecute = false, CreateNoWindow = true };
        using var owner = Process.Start(psi)!;
        try {
            var args = LaunchArgs.Parse(new[] { "--live" });
            var paths = DataPaths.Resolve(args, k => k == "APPDATA" ? appData : null, Path.GetTempPath());
            Assert.True(paths.IsUserProfile);
            string profile = TwoShells.ElectronProfile(k => k == "APPDATA" ? appData : null);
            Directory.CreateDirectory(profile);
            File.WriteAllText(Path.Combine(profile, "shell-state.json"), "{\"restored\":false,\"pid\":" + owner.Id + "}");
            long now = 0;

            // the owner's exe (cmd.exe) sits in the folder this native calls its own: ours, so every file is written
            var mine = WriteGate.For(paths, args, TwoShells.OtherShell(() => TwoShells.Probe(profile, null, Environment.SystemDirectory), () => now));
            foreach (var f in Refused) Assert.Null(mine.Refusal(Path.Combine(paths.DataRoot, f)));
            Assert.Null(mine.Refusal(Path.Combine(paths.DataRoot, "features", "notif-banners.json")));

            // the same session owned from another folder (Electron's sidecar): every one is left for Electron, in words
            var theirs = WriteGate.For(paths, args, TwoShells.OtherShell(() => TwoShells.Probe(profile, null, appData), () => now));
            foreach (var f in Refused) {
                string? why = theirs.Refusal(Path.Combine(paths.DataRoot, f));
                Assert.NotNull(why);
                Assert.Contains("Electron Mantle is running", why);
                Assert.Contains("which is still running", why);
                Assert.EndsWith("is left for it (native writes only as the only shell)", why);
            }
        } finally {
            try { owner.Kill(); owner.WaitForExit(5000); } catch (Exception) { }
            try { Directory.Delete(appData, true); } catch (Exception) { }
        }
    }
}

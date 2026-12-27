using System;
using System.ComponentModel;

namespace Mantle.Core.Platform;

/// <summary>
/// Words the native build says where Electron says "run npm run build:sidecar" (deviation 6, revisited).
/// Native Mantle never builds the sidecar: it runs the Mantle.Sidecar.exe that sits next to
/// MantleNative.exe (the installed layout) or, in a checkout, sidecar\bin\Mantle.Sidecar.exe. So the fix
/// it names is getting a current exe into that place, in the user's terms.
/// </summary>
public static class PlatformWords
{
    public const string Rebuild =
        @"the Mantle.Sidecar.exe next to MantleNative.exe is older than this Mantle; reinstall native Mantle, or in a checkout rebuild the sidecar (sidecar\bin\Mantle.Sidecar.exe) and start again";

    public const string KeepsStopping =
        @"if it keeps stopping, reinstall native Mantle (or rebuild sidecar\bin\Mantle.Sidecar.exe in a checkout)";

    /// What the user reads when an ask threw inside Mantle. An exception's own text may hold a path, a title or a name.
    public const string Threw = "something went wrong in Mantle: try again in a moment";

    /// The answer for an ask that threw: <see cref="Threw"/> for the screen, the kind and code for the log.
    public static PlatformReply Fault(string verb, Exception e, Action<string>? log)
    {
        log?.Invoke($"{verb} threw in Mantle's own code: {Kind(e)}");
        return PlatformReply.Fail(PlatformOutcome.Failed, Threw);
    }

    /// An exception as its type and codes, inner ones too; never its message.
    public static string Kind(Exception e)
    {
        string s = "";
        int depth = 0;
        for (Exception? x = e; x != null && depth < 4; x = x.InnerException, depth++)
            s += $"{(depth == 0 ? "" : " < ")}{x.GetType().Name} 0x{x.HResult:X8}{(x is Win32Exception w ? $" (Windows error {w.NativeErrorCode})" : "")}";
        return s;
    }
}

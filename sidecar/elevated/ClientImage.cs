// ClientImage.cs - which programs may talk to mantle.elevated.exe (lane n-tm-rights, 12-26; the rule was in Program.cs).
//
// Pure and on its own, so that native Mantle's unit tests run this very rule without starting the helper
// (Mantle.Core.Tests links the file, like CrashLoop.cs). It is one of four checks: the session, this, the
// process number in the handshake file and the one-shot token must all hold (Program.Authenticate).
//
// C# 5 only (build.ps1).
using System;
using System.IO;

namespace Mantle {
  internal static class ClientImage {
    // electron.exe, Mantle.Sidecar.exe or MantleNative.exe under one of `roots` (the live tree, the dev tree,
    // a worktree), or MantleNative.exe, and nothing else, under one of `nativeRoots` (its install folder).
    // `why` is the refusal in plain words, or "".
    internal static bool Allowed(string image, string[] roots, string[] nativeRoots, out string why) {
      why = "";
      if (string.IsNullOrEmpty(image)) { why = "the helper could not read the connecting process's image path"; return false; }
      string full;
      try { full = Path.GetFullPath(image); } catch { why = "the connecting process's image path is malformed"; return false; }
      string lower = full.Replace('/', '\\').ToLowerInvariant();
      string leaf = Path.GetFileName(lower);
      bool native = leaf == "mantlenative.exe";
      if (!native && leaf != "electron.exe" && leaf != "mantle.sidecar.exe") {
        why = "the connecting process is not a Mantle sidecar or Electron (" + leaf + ")";
        return false;
      }
      if (Under(lower, roots) || (native && Under(lower, nativeRoots))) return true;
      why = "the connecting process is not under a known Mantle folder";
      return false;
    }

    static bool Under(string lower, string[] roots) {
      if (roots == null) return false;
      foreach (string r in roots) {
        if (string.IsNullOrEmpty(r)) continue;
        string root = r.Replace('/', '\\').ToLowerInvariant().TrimEnd('\\') + "\\";
        if (lower.StartsWith(root, StringComparison.Ordinal)) return true;
      }
      return false;
    }
  }
}

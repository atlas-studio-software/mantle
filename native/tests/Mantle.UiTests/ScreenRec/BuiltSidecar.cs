using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// <summary>The Mantle.Sidecar.exe the tests hand to the app and run themselves (stand-in, probe, test movies). The app's own order
/// (SidecarLocator): beside MantleNative.exe, then the checkout's sidecar\bin, which is where a cloud run builds it; last the native
/// project's own output.</summary>
internal static class BuiltSidecar
{
    const string Exe = "Mantle.Sidecar.exe";
    static string? _path;
    public static string Path => _path ??= Find();

    static string Find()
    {
        string beside = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Host.ExePath)!, Exe);
        string repo = System.IO.Path.Combine(Host.RepoRoot, "sidecar", "bin", Exe);
        string bin = System.IO.Path.Combine(Host.RepoRoot, "native", "src", "Mantle.Sidecar", "bin");
        if (File.Exists(beside)) return beside;
        if (File.Exists(repo)) return repo;
        string refs = System.IO.Path.DirectorySeparatorChar + "ref" + System.IO.Path.DirectorySeparatorChar;
        string? built = !Directory.Exists(bin) ? null : Directory.GetFiles(bin, Exe, SearchOption.AllDirectories)
            .Where(f => !f.Contains(refs)).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        return built ?? throw new AssertFailedException($"no built {Exe}: not {beside}, not {repo}, and none under {bin}");
    }
}

using System;
using System.IO;

namespace Mantle.Core.Boot;

/// <summary>
/// May this copy install its own updates, and where does it keep one? Only the copy Mantle-Setup.exe made may, and only live:
/// the setup renames the folder it installs into, so any other folder has nothing to gain and something to lose. A --test run
/// gets a folder of its own, and only when it runs with a pretend GitHub.
/// </summary>
public static class UpdatePlace
{
    /// One folder below the person's local app data; the installer's script and the uninstaller know the same name.
    public const string Name = "Mantle Update";
    /// Where Mantle-Setup.exe puts Mantle, below the same folder (native/installer/mantle.nsi).
    public static readonly string Home = Path.Combine("Programs", "Mantle");

    /// <summary>The folder for updates, or null: this copy only says that there is a new version.</summary>
    /// <param name="installed">The setup's uninstaller is beside the app (<see cref="FirstStart.IsInstalled"/>).</param>
    /// <param name="hook">What the test hook's variable says; only a test run looks at it.</param>
    public static string? Folder(string appDir, string localAppData, bool installed, bool live, bool test, string? hook, string dataRoot)
    {
        string? real = Path.IsPathFullyQualified(localAppData) ? Path.Combine(localAppData, Name) : null;
        if (test)
        {
            if (string.IsNullOrWhiteSpace(hook) || !Path.IsPathFullyQualified(dataRoot)) return null;
            string own = Path.Combine(dataRoot, Name);
            return real is not null && Same(own, real) ? null : own;
        }
        return live && installed && real is not null && Same(appDir, Path.Combine(localAppData, Home)) ? real : null;
    }

    static bool Same(string a, string b) => string.Equals(Bare(a), Bare(b), StringComparison.OrdinalIgnoreCase);
    static string Bare(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}

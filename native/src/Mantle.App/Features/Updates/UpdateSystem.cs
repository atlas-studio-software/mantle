using System;
using System.Threading.Tasks;
using Mantle.Core.Boot;
using Mantle.Core.Features.Updates;

namespace Mantle.App.Features.Updates;

/// <summary>
/// What only the app knows, for Mantle to install its own updates (<see cref="UpdateParts"/>): where it runs, what is going on
/// at the PC, how to start the installer, and whether this Mantle is really up.
/// </summary>
internal sealed class UpdateSystem
{
    readonly Action<string> _log;
    readonly string _folder;
    readonly long _since = System.Diagnostics.Stopwatch.GetTimestamp();   // made while Mantle starts

    UpdateSystem(string folder, Action<string> log) { _folder = folder; _log = log; }

    /// Null for a copy that may not install updates.
    public static UpdateSystem? Make(bool live, bool test, string? hook, string dataRoot, Action<string> log)
        => UpdatePlace.Folder(AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            Host.Installed, live, test, hook, dataRoot) is { } folder ? new UpdateSystem(folder, log) : null;

    public UpdateParts Parts => new(new UpdateFolder(_folder), Moment, Finish, Start, Up);

    Task Up { get; } = new TaskCompletionSource().Task;

    Task<UpdateMoment> Moment() => Task.FromResult(new UpdateMoment { UpSeconds = System.Diagnostics.Stopwatch.GetElapsedTime(_since).TotalSeconds });

    static Task Finish() => Task.CompletedTask;

    static Task<string?> Start(string file, string arguments, string folder) => Task.FromResult<string?>("this Mantle cannot start an installer yet");
}

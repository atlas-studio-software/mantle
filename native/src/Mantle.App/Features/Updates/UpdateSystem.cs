using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Mantle.Core.Boot;
using Mantle.Core.Data;
using Mantle.Core.Features.Notes;
using Mantle.Core.Features.Updates;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;

namespace Mantle.App.Features.Updates;

/// <summary>
/// What only the app knows, for Mantle to install its own updates (<see cref="UpdateParts"/>): where it runs, what is going on
/// at the PC, how to start the installer, and whether this Mantle is really up. A --test run starts no installer (it writes down
/// what it would have started) and asks Windows nothing about the person at the PC.
/// </summary>
internal sealed class UpdateSystem
{
    /// <summary>What the app lends.</summary>
    /// <param name="Ending">Mantle is on its way out.</param>
    internal sealed record Lent(string DataRoot, SafeFile Files, Stores Stores, Func<bool> Ending, Action<string> Log);

    readonly bool _test;
    readonly string _folder;
    readonly Lent _app;

    UpdateSystem(string folder, bool test, Lent app)
    {
        _folder = folder; _test = test; _app = app;
        Life = new LifeSign(TimeProvider.System, takesOver: !test, app.Ending, l => app.Log("updates: " + l));
    }

    /// Null for a copy that may not install updates.
    public static UpdateSystem? Make(bool live, bool test, string? hook, Lent app)
        => UpdatePlace.Folder(AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            Host.Installed, live, test, hook, app.DataRoot) is { } folder ? new UpdateSystem(folder, test, app) : null;

    public UpdateParts Parts => new(new UpdateFolder(_folder), Moment, Finish, Start, Life.Up);

    /// Hears from the app what makes this Mantle "up".
    public LifeSign Life { get; }

    Task<UpdateMoment> Moment() => Task.FromResult(new UpdateMoment());

    /// Host thread. The notes save through their own gate, as when the pad loses the keyboard; the stores end what they are writing.
    Task Finish()
    {
        NotesFeature.Current?.SaveNow();
        return _app.Stores.WrittenAsync();
    }

    Task<string?> Start(string file, string arguments, string folder)
        => Task.Run(() => _test ? WriteDown(file, arguments, folder) : DetachedStart.Start(file, arguments, folder, l => _app.Log("updates: " + l)));

    /// A test run starts nothing.
    string? WriteDown(string file, string arguments, string folder)
    {
        string path = Path.Combine(_app.DataRoot, PretendStart.FileName);
        return _app.Files.WriteAtomic(path, Encoding.UTF8.GetBytes(PretendStart.Text(file, arguments, folder)), path + ".tmp") is null
            ? null : "the test run could not write down what it would have started";
    }
}

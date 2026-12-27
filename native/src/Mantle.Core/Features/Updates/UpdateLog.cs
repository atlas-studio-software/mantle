using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Mantle.Core.Data;

namespace Mantle.Core.Features.Updates;

/// <summary>
/// update.log in Mantle's data folder: one line per step of the update check. It holds times, versions and plain states,
/// never a path or a name. The newest <see cref="Keep"/> lines stay. Written off the caller's thread, in order; a line that
/// could not be written is lost, and the next one tries again.
/// </summary>
public sealed class UpdateLog(SafeFile files, string dataRoot, TimeProvider? time = null)
{
    public const string Name = "update.log";
    public const int Keep = 200;

    readonly string _path = Path.Combine(dataRoot, Name);
    readonly TimeProvider _time = time ?? TimeProvider.System;
    readonly object _gate = new();
    Task _last = Task.CompletedTask;

    /// The line is on its way; the task is done when it was tried.
    public Task Step(string text)
    {
        string line = _time.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) + " " + text.ReplaceLineEndings(" ");
        lock (_gate) return _last = _last.ContinueWith(_ => Add(line), TaskScheduler.Default);
    }

    void Add(string line)
    {
        try
        {
            string[] had = File.Exists(_path) ? File.ReadAllLines(_path) : [];
            files.WriteAtomic(_path, Encoding.UTF8.GetBytes(string.Join("\n", had.TakeLast(Keep - 1).Append(line)) + "\n"), _path + ".tmp");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the check's own words are in mantle's log too */ }
    }
}

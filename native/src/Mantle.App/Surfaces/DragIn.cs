using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;

namespace Mantle.App.Surfaces;

/// <summary>
/// Files dragged onto a window from another program. The window says what it shows and does; the taking, the one log line per drag
/// (what kinds it carries, never a name or a path) and the errors are here. An error in a handler of WinUI's ends the program, so
/// none leaves this class: it is said once per drag, and the drag goes on.
/// </summary>
internal sealed class DragIn
{
    /// <summary>Files are over the window: show it. Called again while they move, and when Shift changes. False = not now.</summary>
    public required Func<bool, bool> Over { get; init; }
    /// <summary>They have left it, or the drag was given up.</summary>
    public required Action Left { get; init; }
    /// <summary>They were let go here: the paths (none when they could not be read, null for one that has no place on the disk), and whether Shift was down.</summary>
    public required Func<IReadOnlyList<string?>, bool, Task> Dropped { get; init; }
    public required Action<string> Log { get; init; }
    /// <summary>Whether Windows' small copy sign stays beside the pointer.</summary>
    public bool Sign { get; init; }

    bool _in, _said;

    public void Take(UIElement on)
    {
        on.AllowDrop = true;
        on.DragEnter += (_, e) => Moved(e);
        on.DragOver += (_, e) => Moved(e);
        on.DragLeave += (_, _) => { _in = false; Try(Left); };
        on.Drop += Drop;
    }

    void Moved(DragEventArgs e) => Try(() =>
    {
        if (!_in) { _in = true; _said = false; Log($"a drag came in ({Kinds(e.DataView)})"); }
        e.Handled = true;
        e.AcceptedOperation = DataPackageOperation.None;
        if (!Files(e.DataView) || !Over(Shift(e))) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.IsCaptionVisible = false;
        e.DragUIOverride.IsGlyphVisible = Sign;
    });

    async void Drop(object sender, DragEventArgs e)
    {
        var paths = new List<string?>();
        bool shift = false;
        _in = false;
        try
        {
            e.Handled = true;
            shift = Shift(e);
            var wait = e.GetDeferral();
            try { foreach (var i in await e.DataView.GetStorageItemsAsync()) paths.Add(i.Path is { Length: > 0 } p ? p : null); }
            finally { wait.Complete(); }
        }
        catch (Exception x) { Log($"a drop could not be read: {x.GetType().Name} 0x{x.HResult:X8}"); }
        try { await Dropped(paths, shift); }
        catch (Exception x) { Log($"a drop was not taken: {x.GetType().Name} 0x{x.HResult:X8}"); }
    }

    void Try(Action act)
    {
        try { act(); }
        catch (Exception x)
        {
            if (_said) return;
            _said = true;
            Log($"a drag went wrong: {x.GetType().Name} 0x{x.HResult:X8}");
        }
    }

    static bool Shift(DragEventArgs e) => (e.Modifiers & DragDropModifiers.Shift) != 0;
    static bool Files(DataPackageView v) => v.Contains(StandardDataFormats.StorageItems);

    /// <summary>For the log: whether files are carried, and if not, the kinds of data that are.</summary>
    public static string Kinds(DataPackageView v)
    {
        try { return Files(v) ? "files" : "no files; " + string.Join(", ", v.AvailableFormats.Take(8)); }
        catch (Exception x) { return $"unreadable, {x.GetType().Name}"; }  // the other app went away, or refuses to say
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Shell.Levitate;
using Mantle.Core.Features.Files.Model;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;
using Windows.Storage;
using FrameNative = Mantle.App.Surfaces.Bar.Frame.FrameNative;

namespace Mantle.App.Surfaces.Files;

/// <summary>Files dragged out of the window, into it, and over its tabs (FILES-040, 235-237); the column headings' menu (132) and
/// the window's own icon and taskbar identity (024). What is dropped goes to Core, which decides and does the move or copy.</summary>
internal sealed partial class FilesWindow
{
    const double DragDip = 4;                                               // a press that moves this far is a drag, not a click
    Border _dropMark = null!;
    /// What this window itself is dragging, so a drop where it came from is nothing at all.
    string[]? _mine;
    bool _dragOutLive, _dragMouse;

    void BuildDrops()
    {
        _dropMark = new Border
        {
            BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, BorderBrush = B(OwnedInk.AccentKey), Background = B(OwnedInk.AccentKey, .10),
        };
        AutomationProperties.SetAutomationId(_dropMark, "files-drop-mark");
        _root.Children.Add(_dropMark);
        _root.AllowDrop = true;
        _root.DragEnter += (_, e) => Log($"a drag came in ({(e.DataView.Contains(StandardDataFormats.StorageItems) ? "files" : "no files")})");
        _root.DragOver += DropOver;
        _root.DragLeave += (_, _) => Mark(null);
        _root.Drop += Dropped;
        _canvas.DragStarting += Carry;
        _canvas.DropCompleted += (_, _) => { _mine = null; Mark(null); };
    }

    // ---- out ----

    /// The press became a drag: the whole selection goes with it.
    async void DragOut(Microsoft.UI.Input.PointerPoint at)
    {
        if (_dragOutLive || InBin || Cur.Kind == "place" || Cur.Sel.Count == 0) return;
        _dragOutLive = true;
        _dragMouse = at.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;
        try { await _canvas.StartDragAsync(at); }
        catch (OperationCanceledException) { }                              // Carry called it off and has said why; uncaught here it would end all of Mantle
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException) { Log($"the drag did not start ({e.GetType().Name})"); }
        finally { _dragOutLive = false; _mine = null; }
    }

    async void Carry(UIElement sender, DragStartingEventArgs e)
    {
        var wait = e.GetDeferral();
        long since = Now();
        DispatcherQueueTimer? slow = null;
        try
        {
            e.AllowedOperations = DataPackageOperation.Copy | DataPackageOperation.Link;   // never "move": an app told so may delete the originals
            var paths = ChosenPaths().ToArray();
            string n = FilesModel.Plural(paths.Length, "item");
            slow = Once(500, () => Toast($"Getting {n} ready to drag", "Keep holding."));
            slow.Start();
            var list = new JsonArray();
            foreach (string p in paths) list.Add((JsonNode?)JsonValue.Create(p));
            var r = await Call("drag", new JsonObject { ["paths"] = list });
            if (_closing) { e.Cancel = true; return; }
            if (!r.Ok)
            {
                e.Cancel = true;
                Fail("The drag did not start", FilesModel.PlainReason(r.Error));
                return;
            }
            var items = await Task.Run(() => Storage(paths));
            if (_closing) { e.Cancel = true; return; }
            e.Data.SetStorageItems(items, true);
            if (paths.Length > 100) Log($"drag: {paths.Length} items ready in {Now() - since} ms");
            if (Flag(r.Result, "dryRun")) { e.Cancel = true; Toast(Str(r.Result, "reason") ?? "test mode: nothing was dragged"); return; }
            // Let go before they were ready: a drag begun now would drop them at once, on whatever is under the pointer.
            if (_dragMouse && !MouseHeld())
            {
                e.Cancel = true;
                if (Now() - since > 500) Toast("Nothing was dragged", $"The button came up before {n} were ready.");
                return;
            }
            e.DragUI.SetContentFromDataPackage();
            _mine = paths;
        }
        catch (Exception x)                                                 // any storage failure: no drag, and why
        {
            e.Cancel = true;
            Log($"drag: an item could not be handed over ({x.GetType().Name})");
            if (!_closing) Fail("The drag did not start", "Windows could not read one of the items.");
        }
        finally
        {
            if (slow != null) { slow.Stop(); _timers.Remove(slow); }
            wait.Complete();
        }
    }

    static bool MouseHeld() => FrameNative.GetAsyncKeyState(1) < 0 || FrameNative.GetAsyncKeyState(2) < 0;   // either: the buttons may be swapped

    /// Windows' own objects for the items, in their order. Several at a time and off the window's thread: up to a thousand
    /// (Core's limit), each a question to the disk.
    static async Task<IStorageItem[]> Storage(string[] paths)
    {
        var items = new IStorageItem[paths.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, paths.Length), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, _) =>
            items[i] = System.IO.Directory.Exists(paths[i]) ? await StorageFolder.GetFolderFromPathAsync(paths[i]) : await StorageFile.GetFileFromPathAsync(paths[i]));
        return items;
    }

    // ---- in ----

    /// Where a drop at this point would go; <c>Words</c> names it, <c>Tab</c> is a tab to bring forward.
    sealed record DropAt(string Path, string Words, FrameworkElement At, int Tab = -1);

    DropAt? Target(DragEventArgs e)
    {
        if (_ask != null || _tabs.Count == 0) return null;
        foreach (var el in VisualTreeHelper.FindElementsInHostCoordinates(e.GetPosition(null), _root))
        {
            if (el is not FilesCell c) continue;
            if (c.Tag is string place) return new(place, NameOf(place), c);
            if (c.Tag is FilesTab tab && _tabs.IndexOf(tab) is >= 0 and var n) return new(tab.Path, tab.Title, c, n);
            if (ReferenceEquals(c, _list)) break;
        }
        var over = e.GetPosition(_main);
        if (over.X < 0 || over.Y < 0 || over.X > _main.ActualWidth || over.Y > _main.ActualHeight) return null;
        var t = Cur;
        if (!_held && _lay.Count == t.Arr.Shown.Count)
        {
            var p = e.GetPosition(_canvas);
            int i = _lay.HitTest(p.X, p.Y);
            if (i >= 0 && t.Arr.Shown[i] is { D: true, BinKey: null } it && t.PathOf(it) is { Length: > 0 } path && _live.TryGetValue(i, out var row)) return new(path, FilesModel.DisplayName(it.N, it.D, _showExt), row.Cell);
        }
        if (InBin) return new(FilesModel.Recycle, "Recycle Bin", _main);
        return t.Kind == "folder" && !t.Searching && t.Error == null ? new(t.Path, t.Title, _main) : null;
    }

    bool OwnGround(DropAt to) => _mine is { } m && Array.TrueForAll(m, p => FilesModel.SamePath(p, to.Path) || FilesModel.ParentOf(p) is { } up && FilesModel.SamePath(up, to.Path));

    void DropOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        bool files = e.DataView.Contains(StandardDataFormats.StorageItems);
        bool copy = e.Modifiers.HasFlag(DragDropModifiers.Control), move = !copy && e.Modifiers.HasFlag(DragDropModifiers.Shift);
        var to = Target(e);
        if (to is { Tab: >= 0 } && files && to.Tab != _active) { Mark(null); ToTab(to.Tab); e.AcceptedOperation = DataPackageOperation.Copy; return; }   // the tab row is drawn anew; the next move marks it
        if (to == null || OwnGround(to) && !copy) { e.AcceptedOperation = DataPackageOperation.None; Mark(null); return; }
        // Windows is always told "copy": a source told "move" may delete its originals before Core has read them.
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.IsGlyphVisible = false;
        e.DragUIOverride.Caption = !files ? "Only files and folders can be dropped here"
            : to.Path == FilesModel.Recycle ? "Move to the Recycle Bin"
            : FilesModel.IsVirtual(to.Path) ? $"{to.Words} does not take files"
            : copy ? $"Copy to {to.Words}" : move ? $"Move to {to.Words}" : $"Drop into {to.Words}";
        Mark(files && (to.Path == FilesModel.Recycle || !FilesModel.IsVirtual(to.Path)) ? to.At : null);
        if (ReferenceEquals(to.At, _main) || to.Tab < 0) NearEdge(e.GetPosition(_scroll));
    }

    /// Near the list's top or bottom edge the list moves under the drag. Windows repeats DragOver, so there is no timer here.
    void NearEdge(global::Windows.Foundation.Point p)
    {
        if (p.X < 0 || p.X > _scroll.ActualWidth || p.Y < 0 || p.Y > _scroll.ActualHeight) return;
        double by = p.Y < 24 ? -14 : p.Y > _scroll.ActualHeight - 24 ? 14 : 0;
        if (by != 0) _scroll.ChangeView(null, Math.Max(0, _scroll.VerticalOffset + by), null, true);
    }

    void Mark(FrameworkElement? on)
    {
        if (on == null || !on.IsLoaded) { _dropMark.Visibility = Visibility.Collapsed; return; }
        var at = on.TransformToVisual(_root).TransformPoint(default);
        double top = at.Y, end = at.Y + on.ActualHeight;
        if (on is FilesCell { Tag: null })                                  // a row half scrolled away: only what shows
        {
            double y = _scroll.TransformToVisual(_root).TransformPoint(default).Y;
            top = Math.Max(top, y); end = Math.Min(end, y + _scroll.ActualHeight);
        }
        _dropMark.Margin = new Thickness(at.X, top, 0, 0);
        _dropMark.Width = Math.Max(0, Math.Min(on.ActualWidth, _root.ActualWidth - at.X)); _dropMark.Height = Math.Max(0, end - top);
        _dropMark.Visibility = Visibility.Visible;
    }

    async void Dropped(object sender, DragEventArgs e)
    {
        e.Handled = true;
        Mark(null);
        var to = Target(e);
        bool copy = e.Modifiers.HasFlag(DragDropModifiers.Control), move = !copy && e.Modifiers.HasFlag(DragDropModifiers.Shift);
        if (to == null || OwnGround(to) && !copy) return;
        var paths = new List<string>();
        bool unread = false;
        var wait = e.GetDeferral();
        try
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
                foreach (var it in await e.DataView.GetStorageItemsAsync()) if (!string.IsNullOrEmpty(it.Path)) paths.Add(it.Path);
        }
        catch (Exception x) { Log($"drop: the files could not be read ({x.GetType().Name})"); unread = true; }
        finally { wait.Complete(); }
        if (_closing) return;
        if (unread) { Fail("Nothing was dropped", "Windows could not read the files that were dropped here."); return; }
        if (paths.Count == 0) { Toast("Only files and folders can be dropped here"); return; }
        if (to.Path != FilesModel.Recycle && FilesModel.IsVirtual(to.Path)) { Toast($"{to.Words} does not take files"); return; }
        var list = new JsonArray();
        foreach (string p in paths) list.Add((JsonNode?)JsonValue.Create(p));
        string n = FilesModel.Plural(paths.Count, "item");
        if (to.Path == FilesModel.Recycle)
        {
            _ = Run("op", new JsonObject { ["op"] = "recycle", ["items"] = list }, new Job { Label = $"Moving {n} to the Recycle Bin", Op = "recycle", Undo = _ => $"Moved {n} to the Recycle Bin" });
            return;
        }
        var args = new JsonObject { ["paths"] = list, ["dest"] = to.Path };
        if (copy || move) args["effect"] = copy ? "copy" : "move";
        _ = Run("drop", args, new Job { Label = $"{(copy ? "Copying" : move ? "Moving" : "Dropping")} {n} into {to.Words}", Op = "drop", Undo = MovedWords(to.Path), After = PickNew(to.Path) }, to.Path);
    }

    // ---- the item check boxes (FILES-121) ----

    double CheckDip => _checks ? 22 : 0;

    Border MakeCheck(bool grid) => new()
    {
        Width = 16, Height = 16, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = B("LvBarInk3"),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = grid ? VerticalAlignment.Top : VerticalAlignment.Center,
        Margin = grid ? new Thickness(8, 8, 0, 0) : new Thickness(10, 0, 0, 0), IsHitTestVisible = false,
        Child = G("\uE73E", 10, OwnedInk.AccentOnKey).In(g => g.Visibility = Visibility.Collapsed),
    };

    void PaintCheck(Border c, bool on)
    {
        var tick = c.Child;
        if ((tick.Visibility == Visibility.Visible) == on) return;
        tick.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        c.Background = on ? B(OwnedInk.AccentKey) : null;
        c.BorderBrush = on ? B(OwnedInk.AccentKey) : B("LvBarInk3");
    }

    /// The press landed on the row's box: it ticks that row and leaves the others alone.
    bool OnCheck(int i, double x, double y)
    {
        if (!_checks) return false;
        var (left, top) = _lay.At(i);
        if (_lay.Mode == "grid") return x - left < 28 && y - top < 28;
        double at = 0;
        if (_lay.Mode == "details") foreach (var c in Cur.Cols) { if (c.Id == "name") break; at += c.Width; }
        return x - left - at is >= 4 and < 30;
    }

    // ---- small windows (FILES-033) ----

    RowDefinitionCollection _rows = null!;
    Button _refresh = null!;
    bool _slim;

    /// Under 640 wide, Refresh (F5) goes and Sort and View move into the More menu; under 460 high, the two bars get thinner.
    void Narrow(double w, double h)
    {
        if (w <= 0 || h <= 0 || _tabs.Count == 0) return;
        bool slim = w < 640;
        _refresh.Visibility = slim ? Visibility.Collapsed : Visibility.Visible;
        if (_navDip == 0) { _navDip = _rows[1].Height.Value; _cmdDip = _rows[2].Height.Value; }
        _rows[1].Height = new GridLength(h < 460 ? Math.Min(40, _navDip) : _navDip);
        _rows[2].Height = new GridLength(h < 460 ? Math.Min(36, _cmdDip) : _cmdDip);
        if (slim != _slim) { _slim = slim; BarRender(); }
    }
    double _navDip, _cmdDip;

    // ---- which columns ----

    void ColsMenu(double x, double y)
    {
        var t = Cur;
        var have = t.Cols.Select(c => c.Id).ToHashSet();
        ShowMenu("Columns", x, y, FilesModel.ColSet(t.ColKind).All.Select(id => (FilesMenuItem?)new FilesMenuItem(FilesModel.ColLabel(id, t.ColKind), () => ToggleCol(id), On: id != "name", Checked: have.Contains(id), Why: "The name is always shown")).ToList());
    }

    void ToggleCol(string id)
    {
        var t = Cur;
        if (t.Cols.Exists(c => c.Id == id)) t.SetCols(t.Cols.Where(c => c.Id != id).ToList());
        else t.SetCols(FilesModel.ParseCols(FilesModel.EncodeCols(t.Cols).Append(id), t.ColKind));
        Render();
        SaveView();
    }

    // ---- the window's own icon and taskbar identity ----

    [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, in Guid iid, out IntPtr store);
    [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid Set; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] struct PropValue { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Text; }

    unsafe void Identity()
    {
        try { _win!.AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "icons", "mantle-files.ico")); }
        catch (Exception e) { Log($"the window's icon was not set ({e.GetType().Name})"); }
        int hr = SHGetPropertyStoreForWindow(_hwnd, new Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), out IntPtr store);
        if (hr >= 0 && store != IntPtr.Zero)
        {
            var key = new PropKey { Set = new Guid("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3"), Id = 5 };   // PKEY_AppUserModel_ID
            var value = new PropValue { Type = 31, Text = Marshal.StringToCoTaskMemUni("Mantle.Files") };
            var v = *(IntPtr**)store;
            hr = ((delegate* unmanaged<IntPtr, PropKey*, PropValue*, int>)v[6])(store, &key, &value);
            if (hr >= 0) hr = ((delegate* unmanaged<IntPtr, int>)v[7])(store);
            Marshal.FreeCoTaskMem(value.Text);
            ((delegate* unmanaged<IntPtr, uint>)v[2])(store);
        }
        if (hr < 0) Log($"the window's taskbar identity was not set (0x{hr:X8})");
    }
}

using System;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Files;

/// <summary>
/// A thing in the Files window a person (or a screen reader, or a test) can point at: a file row, a place at the side, a
/// tab, and the list itself. It draws its own hover and chosen fill, says its control type, and answers Invoke
/// (<see cref="Act"/>) and Select (<see cref="Pick"/>, <see cref="IsOn"/>) so everything the mouse does works without one.
/// </summary>
internal sealed partial class FilesCell : ContentControl
{
    readonly AutomationControlType _type;
    public Action? Act, Pick;
    public Func<bool>? IsOn, HasKeys;
    public readonly Border Plate = new() { BorderThickness = new Thickness(0) };
    Brush? _rest, _over;
    bool _in, _middle;

    public FilesCell(AutomationControlType type, double radius = 8)
    {
        _type = type;
        IsTabStop = false; UseSystemFocusVisuals = false;
        IsDoubleTapEnabled = false;                                         // or the second of two quick clicks is a "double tap" and no click at all
        HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch;
        Padding = new Thickness(0);
        Plate.CornerRadius = new CornerRadius(radius);
        Content = Plate;
        PointerEntered += (_, _) => { _in = true; Paint(); };
        PointerExited += (_, _) => { _in = false; Paint(); };
        PointerCanceled += (_, _) => { _in = false; Paint(); };
        // WinUI calls the wheel button's click a tap as well: a place that opened behind would be gone to, too.
        PointerPressed += (_, e) => _middle = e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed;
        Tapped += (_, e) => { if (_middle) e.Handled = true; };
    }

    public void Fill(Brush? rest, Brush? over) { if (ReferenceEquals(rest, _rest) && ReferenceEquals(over, _over)) return; _rest = rest; _over = over; Paint(); }
    public void NotIn() { _in = false; Paint(); }
    void Paint() { var b = _in ? _over : _rest; if (!ReferenceEquals(Plate.Background, b)) Plate.Background = b; }

    /// A stop for the Tab key that Enter and Space press.
    public void Stop()
    {
        IsTabStop = true; UseSystemFocusVisuals = true; FocusVisualMargin = new Thickness(-1);
        KeyDown += (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement f && !ReferenceEquals(f, this)) return;
            if (e.Key is not (global::Windows.System.VirtualKey.Enter or global::Windows.System.VirtualKey.Space)) return;
            e.Handled = true;
            Act?.Invoke();
        };
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FilesCellPeer(this, _type);
}

internal sealed partial class FilesCellPeer : FrameworkElementAutomationPeer, IInvokeProvider, ISelectionItemProvider
{
    readonly FilesCell _cell;
    readonly AutomationControlType _type;
    public FilesCellPeer(FilesCell cell, AutomationControlType type) : base(cell) { _cell = cell; _type = type; }
    protected override AutomationControlType GetAutomationControlTypeCore() => _type;
    protected override string GetClassNameCore() => "Files" + _type;
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
    protected override bool IsKeyboardFocusableCore() => _cell.HasKeys != null || base.IsKeyboardFocusableCore();
    protected override bool HasKeyboardFocusCore() => _cell.HasKeys?.Invoke() ?? base.HasKeyboardFocusCore();
    protected override object? GetPatternCore(PatternInterface p) =>
        p == PatternInterface.Invoke && _cell.Act != null ? this : p == PatternInterface.SelectionItem && _cell.IsOn != null ? this : base.GetPatternCore(p);
    public void Invoke() { var act = _cell.Act; if (act != null) _cell.DispatcherQueue.TryEnqueue(() => act()); }
    public bool IsSelected => _cell.IsOn?.Invoke() ?? false;
    public IRawElementProviderSimple? SelectionContainer => null;
    public void Select() { if (_cell.Pick != null) _cell.Pick(); else _cell.Act?.Invoke(); }
    public void AddToSelection() { if (!IsSelected) Select(); }
    public void RemoveFromSelection() { }
}

/// The edge of a column heading: the pointer says it can be dragged.
internal sealed partial class FilesGrip : Grid
{
    public FilesGrip()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        Background = new SolidColorBrush(default);
        Width = 9;
    }
}

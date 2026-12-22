using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Clipboard;

// WinUI panels make no automation peer, so the rows and the small buttons bring their own, as Electron's roles do
// (ui/clipboard/index.html): a row is an option (list item: selected, invoke = paste), a button a button (invoke; the pin
// also says pressed or not). They are plain panels, not Buttons: 25 rows with two templated Buttons each would cost the open.

/// <summary>One row of the history.</summary>
internal sealed partial class ClipRow : Grid
{
    public required Action Select { get; init; }
    public required Action Paste { get; init; }
    public required ClipRowParts Parts { get; init; }
    public bool Selected { get; set; }
    public bool Hover { get; set; }
    protected override AutomationPeer OnCreateAutomationPeer() => new ClipRowPeer(this);
}

/// <summary>What a row redraws: its tick and its two buttons' place (the buttons are made when they first show).</summary>
internal sealed class ClipRowParts
{
    public required Border Tick { get; init; }
    public required StackPanel Acts { get; init; }
    public ClipButton? Pin, Delete;
}

internal sealed partial class ClipRowPeer : FrameworkElementAutomationPeer, ISelectionItemProvider, IInvokeProvider
{
    readonly ClipRow _row;
    public ClipRowPeer(ClipRow row) : base(row) { _row = row; }
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
    protected override string GetClassNameCore() => "ClipRow";
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
    protected override object GetPatternCore(PatternInterface p) =>
        p is PatternInterface.SelectionItem or PatternInterface.Invoke ? this : base.GetPatternCore(p);
    public bool IsSelected => _row.Selected;
    public IRawElementProviderSimple SelectionContainer => null!;
    public void Select() => _row.Select();
    public void AddToSelection() => _row.Select();
    public void RemoveFromSelection() { }                                  // one row is always the chosen one
    public void Invoke() => _row.Paste();
}

/// <summary>A small quiet button: a glyph or a word, no fill until the pointer is on it. Never takes the keyboard from the
/// filter by a click; <c>Clear all</c> is also a Tab stop.</summary>
internal sealed partial class ClipButton : Grid
{
    readonly Action _run;
    readonly Brush _rest, _hover, _down;
    bool _on = true;

    public ClipButton(string id, string name, UIElement face, Action run, Brush rest, Brush hover, Brush down)
    {
        (_run, _rest, _hover, _down) = (run, rest, hover, down);
        CornerRadius = new CornerRadius(4);
        Background = rest;
        IsDoubleTapEnabled = false;                                        // two quick clicks are two clicks
        AutomationProperties.SetAutomationId(this, id);
        AutomationProperties.SetName(this, name);
        Children.Add(face);
        PointerEntered += (_, _) => { if (_on) Background = _hover; };
        PointerExited += (_, _) => Background = _rest;
        PointerCanceled += (_, _) => Background = _rest;
        PointerPressed += (_, _) => { if (_on) Background = _down; };
        PointerReleased += (_, _) => { if (_on) Background = _hover; };
        Tapped += (_, e) => { e.Handled = true; Run(); };                  // never also a click on the row
    }

    /// Null: not a toggle. Else what aria-pressed said.
    public bool? Pressed { get; init; }

    public bool On
    {
        get => _on;
        set { _on = value; Opacity = value ? 1 : 0.45; if (!value) Background = _rest; }
    }

    public void Run() { if (_on) _run(); }

    protected override AutomationPeer OnCreateAutomationPeer() => new ClipButtonPeer(this);
}

internal sealed partial class ClipButtonPeer : FrameworkElementAutomationPeer, IInvokeProvider, IToggleProvider
{
    readonly ClipButton _b;
    public ClipButtonPeer(ClipButton b) : base(b) { _b = b; }
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
    protected override string GetClassNameCore() => "ClipButton";
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
    protected override bool IsEnabledCore() => _b.On;
    protected override object GetPatternCore(PatternInterface p) =>
        p == PatternInterface.Invoke || (p == PatternInterface.Toggle && _b.Pressed != null) ? this : base.GetPatternCore(p);
    public void Invoke() => _b.Run();
    public ToggleState ToggleState => _b.Pressed == true ? ToggleState.On : ToggleState.Off;
    public void Toggle() => _b.Run();
}

using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.TopBar;

// The controls of the App power rows (TopBarSurface.Apps.cs). WinUI panels make no automation peer, so these bring their
// own with Electron's roles (TOP-135): a row is a menu item that expands, a switch and the box toggle, a chip is one radio
// button of its group. Plain panels, not Buttons: a Button would take Enter, Space and the arrows for itself, and the keys
// here are Mantle.Core's (TopBarApps.Key). They draw nothing themselves: Paint is called when what they show changed.

internal enum AppRole { Row, Switch, Chip, Check, Button }

internal sealed partial class AppCtl : Grid
{
    bool _on, _usable = true;
    bool? _expanded;

    /// <param name="press">a click (false) or a screen reader's press (true).</param>
    public AppCtl(AppRole role, string id, Action<bool> press)
    {
        Role = role; Press = press;
        IsTabStop = true; UseSystemFocusVisuals = true;
        IsDoubleTapEnabled = false;                                        // two quick clicks are two clicks
        AutomationProperties.SetAutomationId(this, id);
        PointerEntered += (_, _) => { Over = true; Paint?.Invoke(); };
        PointerExited += (_, _) => { Over = false; Paint?.Invoke(); };
        PointerCanceled += (_, _) => { Over = false; Paint?.Invoke(); };
        Tapped += (_, e) => { e.Handled = true; if (_usable) Press(false); };
    }

    public AppRole Role { get; }
    public Action<bool> Press { get; }
    public Action? Paint { get; set; }
    public bool Over { get; private set; }

    /// A switch or box that is on, or the picked chip.
    public bool On
    {
        get => _on;
        set
        {
            if (_on == value) return;
            _on = value;
            Paint?.Invoke();
            if (FrameworkElementAutomationPeer.FromElement(this) is not { } p) return;
            if (Role == AppRole.Chip) p.RaisePropertyChangedEvent(SelectionItemPatternIdentifiers.IsSelectedProperty, !value, value);
            else p.RaisePropertyChangedEvent(TogglePatternIdentifiers.ToggleStateProperty, AppCtlPeer.State(!value), AppCtlPeer.State(value));
        }
    }

    public bool Usable
    {
        get => _usable;
        set { if (_usable == value) return; _usable = value; Paint?.Invoke(); }
    }

    /// A row's panel: open, folded, or (null) none to open.
    public bool? Expanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            var was = _expanded;
            _expanded = value;
            FrameworkElementAutomationPeer.FromElement(this)?.RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, AppCtlPeer.Fold(was), AppCtlPeer.Fold(value));
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new AppCtlPeer(this);
}

internal sealed partial class AppCtlPeer : FrameworkElementAutomationPeer, IInvokeProvider, IToggleProvider, IExpandCollapseProvider, ISelectionItemProvider
{
    readonly AppCtl _c;
    public AppCtlPeer(AppCtl c) : base(c) { _c = c; }

    public static ToggleState State(bool on) => on ? ToggleState.On : ToggleState.Off;
    public static ExpandCollapseState Fold(bool? open) => open switch { true => ExpandCollapseState.Expanded, false => ExpandCollapseState.Collapsed, _ => ExpandCollapseState.LeafNode };

    protected override AutomationControlType GetAutomationControlTypeCore() => _c.Role switch
    {
        AppRole.Row => AutomationControlType.MenuItem, AppRole.Chip => AutomationControlType.RadioButton,
        AppRole.Check => AutomationControlType.CheckBox, _ => AutomationControlType.Button,
    };
    protected override string GetClassNameCore() => _c.Role == AppRole.Switch ? "ToggleSwitch" : "App" + _c.Role;
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
    protected override bool IsEnabledCore() => _c.Usable;
    protected override object GetPatternCore(PatternInterface p) => p switch
    {
        PatternInterface.Invoke when _c.Role is AppRole.Row or AppRole.Button => this,
        PatternInterface.ExpandCollapse when _c.Role == AppRole.Row => this,
        PatternInterface.Toggle when _c.Role is AppRole.Switch or AppRole.Check => this,
        PatternInterface.SelectionItem when _c.Role == AppRole.Chip => this,
        _ => base.GetPatternCore(p),
    };

    void Go() { if (_c.Usable) _c.Press(true); }
    public void Invoke() => Go();
    public void Toggle() => Go();
    public ToggleState ToggleState => State(_c.On);
    public ExpandCollapseState ExpandCollapseState => Fold(_c.Expanded);
    public void Expand() { if (_c.Expanded == false) Go(); }
    public void Collapse() { if (_c.Expanded == true) Go(); }
    public bool IsSelected => _c.On;
    public IRawElementProviderSimple SelectionContainer => null!;
    public void Select() => Go();
    public void AddToSelection() => Go();
    public void RemoveFromSelection() { }                                  // one chip is always the picked one
}

/// <summary>A named group for a screen reader: the rows, or a panel's chips.</summary>
internal sealed partial class AppGroup : Grid
{
    public AppGroup(string name) => AutomationProperties.SetName(this, name);
    protected override AutomationPeer OnCreateAutomationPeer() => new AppGroupPeer(this);
}

internal sealed partial class AppGroupPeer : FrameworkElementAutomationPeer
{
    public AppGroupPeer(AppGroup g) : base(g) { }
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
    protected override string GetClassNameCore() => "AppGroup";
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
}

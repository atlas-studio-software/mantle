using System;
using Mantle.Core.Features.Emoji;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace Mantle.App.Surfaces.Emoji;

/// <summary>One cell of the grid, used again for another emoji when it leaves the view: an option of the list (selected, invoke =
/// type it). It never takes focus.</summary>
internal sealed partial class EmojiCell : Grid
{
    public readonly TextBlock Face = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsTextSelectionEnabled = false };
    public int Index = -1;
    public EmojiItem? Item;
    public Func<int, bool> IsSelected = _ => false;
    public Action<int> Select = _ => { };
    public Action<int, bool> Pick = (_, _) => { };

    public EmojiCell()
    {
        CornerRadius = new CornerRadius(8);
        IsDoubleTapEnabled = false;                                        // two quick clicks are two picks
        AutomationProperties.SetAccessibilityView(Face, AccessibilityView.Raw);
        Children.Add(Face);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new EmojiCellPeer(this);
}

internal sealed partial class EmojiCellPeer : FrameworkElementAutomationPeer, ISelectionItemProvider, IInvokeProvider
{
    readonly EmojiCell _c;
    public EmojiCellPeer(EmojiCell c) : base(c) { _c = c; }
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
    protected override string GetClassNameCore() => "EmojiCell";
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
    protected override object GetPatternCore(PatternInterface p) =>
        p is PatternInterface.SelectionItem or PatternInterface.Invoke ? this : base.GetPatternCore(p);
    public bool IsSelected => _c.IsSelected(_c.Index);
    public IRawElementProviderSimple SelectionContainer => null!;
    public void Select() => _c.Select(_c.Index);
    public void AddToSelection() => _c.Select(_c.Index);
    public void RemoveFromSelection() { }
    public void Invoke() => _c.Pick(_c.Index, false);
}

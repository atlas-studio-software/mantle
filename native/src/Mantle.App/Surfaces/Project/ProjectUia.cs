using System;
using Mantle.Core.Features.Project;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace Mantle.App.Surfaces.Project;

/// <summary>One of the four choices: an option of the list (role=option: selected, disabled with its reason, invoke = pick).</summary>
internal sealed partial class ProjectRowView : Grid
{
    public required string Id { get; init; }
    public required Action Select { get; init; }
    public required Action Pick { get; init; }
    public bool Selected { get; set; }
    public bool Off { get; set; }
    public Border Plate = null!;
    public TextBlock Label = null!, Why = null!, Now = null!;
    public Canvas Art = null!;
    /// What it draws now, so a second that ticks repaints nothing.
    public ProjectRow? Drawn { get; set; }
    protected override AutomationPeer OnCreateAutomationPeer() => new ProjectRowPeer(this);
}

internal sealed partial class ProjectRowPeer : FrameworkElementAutomationPeer, ISelectionItemProvider, IInvokeProvider
{
    readonly ProjectRowView _row;
    public ProjectRowPeer(ProjectRowView row) : base(row) { _row = row; }
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
    protected override string GetClassNameCore() => "ProjectRow";
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
    protected override bool IsEnabledCore() => !_row.Off;
    protected override object GetPatternCore(PatternInterface p) =>
        p is PatternInterface.SelectionItem or PatternInterface.Invoke ? this : base.GetPatternCore(p);
    public bool IsSelected => _row.Selected;
    public IRawElementProviderSimple SelectionContainer => null!;
    public void Select() => _row.Select();
    public void AddToSelection() => _row.Select();
    public void RemoveFromSelection() { }
    public void Invoke() => _row.Pick();
}

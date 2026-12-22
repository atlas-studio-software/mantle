using System;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace Mantle.App.Surfaces.Clips;

/// <summary>A drawn slider (the play head's line and the two trim handles) that a screen reader and a test can read and set:
/// the drawing is its children, the value is in milliseconds.</summary>
internal sealed partial class ClipsRange : Grid
{
    public double Value, Max;
    public Action<double>? Set;

    protected override AutomationPeer OnCreateAutomationPeer() => new ClipsRangePeer(this);
}

internal sealed partial class ClipsRangePeer : FrameworkElementAutomationPeer, IRangeValueProvider
{
    readonly ClipsRange _of;
    public ClipsRangePeer(ClipsRange of) : base(of) { _of = of; }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
    protected override string GetClassNameCore() => "ClipsRange";
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
    protected override object GetPatternCore(PatternInterface p) => p == PatternInterface.RangeValue ? this : base.GetPatternCore(p);

    public bool IsReadOnly => _of.Set == null;
    public double Value => _of.Value;
    public double Minimum => 0;
    public double Maximum => _of.Max;
    public double SmallChange => 100;
    public double LargeChange => 1000;
    public void SetValue(double value)
    {
        if (!IsEnabled()) throw new ElementNotEnabledException();
        _of.Set?.Invoke(Math.Clamp(value, 0, _of.Max));
    }
}

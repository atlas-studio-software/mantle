using Mantle.Core.Features.BarShell;

namespace Mantle.Core.Features.WindowList;

/// <summary>An app's tooltip on the bar (ui/bar/bar.js updateCell; BAR-053, BAR-054, BAR-304), without the kept-on-top and badge
/// lines the bar adds after it.</summary>
public static class TaskTip
{
    public static string For(TaskItem it)
    {
        string name = it.Name.Length > 0 ? it.Name : it.Exe ?? it.Id;
        int n = it.Windows.Count;
        string tip = name + (n > 0 ? " — " + n + (n == 1 ? " window" : " windows") : "");
        if (it.Icon == null) tip += "\n(no icon: " + PlainWords.Plain(string.IsNullOrEmpty(it.IconReason) ? "Windows gave no reason" : it.IconReason) + ")";
        if (it.Mantle is { } a) {
            tip += "\n(" + (it.Kind == "pinned" && !it.SelfPin ? "Mantle's, in place of " + a.WindowsName + "; " : "") + "right-click: " + a.WindowsName + ")";
            if (it.StandInReason is { Length: > 0 } why) tip += "\n(" + PlainWords.Plain(why) + ")";
        }
        return tip + (it.Kind == "pinned" ? "\nMiddle-click for a new window, right-click for more" : "\nRight-click for more");
    }
}

using System;
using Mantle.Core.Features.TaskManager.Kit;
using Microsoft.UI.Xaml;

namespace Mantle.App.Surfaces.TaskManagerWindow;

/// <summary>Marks the drawing of one page of the task manager: <c>[TaskPageView("details")]</c> on a class made from
/// <see cref="TaskPageView"/>. It is found at build time, so a page adds its own files and edits none.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class TaskPageViewAttribute : Attribute
{
    public TaskPageViewAttribute(string id) { Id = id; }
    /// The id of the page it draws.
    public string Id { get; }
}

/// <summary>One drawing the build found.</summary>
internal sealed record TaskPageViewSource(string Id, Func<TaskPageView> Make);

/// <summary>
/// How a page looks beyond the shell and the shared table. A page whose list is all it has needs none. Everything here runs on
/// the window's thread; the view is made when its page is first shown and kept until the window closes.
/// </summary>
internal abstract class TaskPageView
{
    protected TaskUi Ui { get; private set; } = null!;
    protected TaskShell Shell { get; private set; } = null!;
    protected TaskPage Page { get; private set; } = null!;

    internal FrameworkElement? Attach(TaskUi ui, TaskShell shell, TaskPage page)
    {
        Ui = ui; Shell = shell; Page = page;
        return Make();
    }

    /// <summary>Built once. For a page with a table it stands above the list (null = nothing there); for one without, it is the
    /// whole page and scrolls by itself.</summary>
    protected abstract FrameworkElement? Make();

    /// <summary>Write what moved into the elements already there: never build them again on a sample. Called only while the
    /// page is on screen. <see cref="ShellPart.Numbers"/> = new numbers.</summary>
    public virtual void Draw(ShellPart what) { }

    /// <summary>The body of a question this page asked with its own <see cref="AskBody"/>. Made for each question. Null = its
    /// words only.</summary>
    public virtual FrameworkElement? Ask(AskBody body) => null;

    /// The page left the screen: stop anything that moves.
    public virtual void Hidden() { }

    /// Set by the window: the page could not be drawn, and says so in its own place.
    internal Action<Exception>? Broke;
    /// Drawing begun by the layout (a new size), not by the shell: a failure there would end Mantle, so it is the page's own.
    protected void Safely(Action draw)
    {
        try { draw(); }
        catch (Exception e) when (e is not OutOfMemoryException && Broke != null) { Broke(e); }
    }

    /// Where the keyboard goes when the page opens and it has no table.
    public virtual void Focus() { }
}

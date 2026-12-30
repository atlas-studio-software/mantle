using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager.Kit;

/// <summary>Marks a page of the task manager. The build finds every marked class and puts it in
/// <c>Mantle.Generated.TaskPageCatalog</c>, so a new page is a new file and nothing else.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class TaskPageAttribute : Attribute
{
    public TaskPageAttribute(string id) { Id = id; }
    /// Lower-case, for ever: it is saved, and other parts of Mantle open the page by it ("taskmgr:game").
    public string Id { get; }
}

/// <summary>A page the build found.</summary>
public sealed record TaskPageSource(string Id, Func<TaskPage> Make);

/// <summary>Where a page's line is in the rail.</summary>
public enum PagePlace
{
    Main,
    /// Under a line of its own.
    Apart,
    /// At the bottom, always in sight.
    Foot,
}

/// <summary>What a page was opened with: the process to choose, or any words it knows.</summary>
public sealed record PageArg(int Pid = 0, string? Created = null, string? Text = null);

/// <summary>A button of the command bar. Pressing it hands <paramref name="Do"/> to <see cref="TaskPage.DoAsync"/>.</summary>
public sealed record PageCommand(string Do, string Label, string Icon)
{
    /// Greyed, and why (the tooltip).
    public string? Off { get; init; }
    /// The tooltip in place of the label and the keys.
    public string? Tip { get; init; }
    public string? Keys { get; init; }
    /// A button that opens a menu.
    public IReadOnlyList<MenuItem>? Menu { get; init; }
    /// A button that stays pressed. Null = an ordinary one.
    public bool? Checked { get; init; }
    /// In the "..." menu and not on the bar.
    public bool More { get; init; }

    public string Hint => Off ?? Tip ?? (Keys is null ? Label : $"{Label} ({Keys})");
}

/// <summary>Who answers a read.</summary>
public enum ReadRoad
{
    /// Mantle's own helper program, with the person's own rights.
    Own,
    /// The administrator helper when it is set up, else <see cref="Own"/>.
    AdminFirst,
    /// Only the administrator helper: without it nothing is asked.
    Admin,
}

/// <summary>One thing a page asks Windows for, again and again while it is on screen. The list of processes, the
/// machine's CPU and memory, and the totals of disk and network come by themselves on every page.</summary>
public sealed record PageRead(string Name, string Verb)
{
    /// What to ask with. It gets true when the page was just opened, refreshed or acted on. Null back = not this time.
    public Func<bool, JsonObject?>? Args { get; init; }
    /// How long an answer is good for. Null = asked with every sample.
    public TimeSpan? Every { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);
    /// It takes seconds: the sample does not wait for it.
    public bool Beside { get; init; }
    /// Asked once this sample's list of processes is in, because the question names some of them.
    public bool AfterList { get; init; }
    public ReadRoad Road { get; init; }

    public const string PerfName = "perf", GpuName = "gpu", NetName = "net";
    /// GPU use of each process and of the machine (<see cref="World.Gpu"/>).
    public static PageRead Gpu { get; } = new(GpuName, "taskmgr.gpu") { Timeout = TimeSpan.FromSeconds(4) };
    /// Each process's network use (<see cref="World.Net"/>): the shell starts and stops Windows' trace itself.
    public static PageRead Net { get; } = new(NetName, "taskmgr.netsample") { Road = ReadRoad.Admin };
    /// Every number of the Performance page in place of the short read each page gets. The helper takes both only as true or false.
    public static PageRead FullPerf { get; } = new(PerfName, "taskmgr.perf")
    { Args = _ => new JsonObject { ["full"] = true, ["cores"] = true }, Timeout = TimeSpan.FromSeconds(4) };
    public static PageRead FullGpu { get; } = Gpu with { Args = _ => new JsonObject { ["full"] = true } };
}

/// <summary>How far a read is.</summary>
public enum ReadState { Waiting, Ready, Failed, TooOld }

/// <summary>A read's state and, when it failed, why.</summary>
public sealed record ReadLook(ReadState State, string? Why = null)
{
    public static ReadLook Waiting { get; } = new(ReadState.Waiting);
    public static ReadLook Ready { get; } = new(ReadState.Ready);
}

/// <summary>
/// One page: its place in the rail, what it reads, its rows, its buttons and what they do. It draws nothing. All of it
/// runs on the host thread. The shell calls <see cref="Take"/> for each answer, then <see cref="Sampled"/> once.
/// </summary>
public abstract class TaskPage
{
    private TaskShell? _shell;

    public string Id { get; internal set; } = "";
    public abstract string Title { get; }
    /// Lines on a 16 x 16 grid, as SVG path data ("M2 8h12").
    public abstract string Icon { get; }
    /// The rail goes by this, smallest first.
    public abstract int Order { get; }
    public virtual PagePlace Place => PagePlace.Main;

    /// The page's list, or null for a page without one.
    public virtual ITaskTable? Table => null;
    /// The search box works here.
    public virtual bool Search => Table is not null;
    /// What a screen reader says when the list takes the keys: the page and the keys that work on it.
    public virtual string ListWords => $"{Title}. Up and down to choose, the menu key for more.";
    /// A few words beside the title.
    public virtual string? Extra => null;
    /// Shown when the list is empty and nothing is searched for.
    public virtual string Empty => "Nothing to show.";
    /// The page's buttons, after "Run new task".
    public virtual IReadOnlyList<PageCommand> Commands => Array.Empty<PageCommand>();
    public virtual IReadOnlyList<MenuItem> RowMenu(TableItem row) => Array.Empty<MenuItem>();
    /// Buttons on the row itself. Asked again when the row's <see cref="TableItem.Version"/> moved.
    public virtual IReadOnlyList<MenuItem> RowButtons(TableItem row) => Array.Empty<MenuItem>();
    /// Only asked while the page is on screen.
    public virtual IReadOnlyList<PageRead> Reads => Array.Empty<PageRead>();
    /// The read the page cannot do without; its state is the page's. Null = the list of processes, "" = none of them.
    public virtual string? Main => null;

    /// The page came on screen (each time), with what it was opened with.
    public virtual void Shown(PageArg? arg) { }
    public virtual void Hidden() { }
    /// The answer to one of <see cref="Reads"/>. Copy what is kept: the element is gone after this call.
    public virtual void Take(string read, JsonElement result) { }
    public virtual void Failed(string read, string why) { }
    /// New numbers are in: make the rows again. Also called when a setting changed.
    public virtual void Sampled() { }

    /// A button, or a line of a menu. <paramref name="row"/> is the row the menu was opened on.
    public virtual ValueTask<OpAnswer> DoAsync(string id, TableItem? row) => new(OpAnswer.No(TaskCalls.NoCommand(id)));
    /// Delete, and Alt+E. Null = this page has no End task.
    public virtual ValueTask<OpAnswer>? EndTask() => null;
    /// Enter or a double click on a row.
    public virtual ValueTask<OpAnswer>? Enter(TableItem row) => null;
    /// Keys of the page's own (Ctrl+C on the graphs). The shell's keys come first; true = it was for this page.
    public virtual bool Press(KeyPress key) => false;

    /// The buttons or the words changed without a sample.
    public event Action? Changed;
    protected void Redraw() => Changed?.Invoke();

    protected TaskShell Shell => _shell ?? throw new SaidException("The page is not in a shell yet.");
    protected World World => Shell.World;
    protected bool Attached => _shell is not null;
    internal void Attach(TaskShell shell, string id) { Id = id; _shell = shell; Made(); }
    /// The shell is there: read the page's saved choices.
    protected virtual void Made() { }
}

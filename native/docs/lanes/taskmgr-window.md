# Task manager window: how a page is drawn

For the page lanes. The window is `src/Mantle.App/Surfaces/TaskManagerWindow/`. It draws whatever the kit's shell model (`TaskShell`) holds, so a page brings its Core class and, only if a list is not all it has, one drawing file. You edit nothing shared. Read `taskmgr-kit.md` first: it is the Core half.

## Add a page

1. Core: `src/Mantle.Core/Features/TaskManager/Pages/JobsPage.cs`, a `TaskPage` with `[TaskPage("jobs")]`. The rail, the title, the command bar, the menus, the search, the loading, empty and failed states, the note lines, the table, the keys and the questions come with it. A page with a table is on screen now, with no drawing file.
2. App, if it draws more than a list: `src/Mantle.App/Surfaces/TaskManagerWindow/Views/JobsView.cs`, with `[TaskPageView("jobs")]` (the same id). The build finds it.
3. Tests: `tests/Mantle.Core.Tests/Features/TaskManager/Pages/JobsPageTests.cs` on `ShellRig`, and `tests/Mantle.UiTests/TaskManager/JobsTests.cs` on `TaskRun`.

```csharp
[TaskPageView("jobs")]
internal sealed class JobsView : TaskPageView
{
    TextBlock _words = null!;

    protected override FrameworkElement? Make()
    {
        _words = Ui.T("", 12, "LvBarInk2");
        return TaskUi.Named(_words, "Jobs", "taskmgr.jobs");
    }

    public override void Draw(ShellPart what)
    {
        if (Page is JobsPage p && _words.Text != p.Words) _words.Text = p.Words;
    }
}
```

- `Make` runs once, when the page is first shown. With a table it is the strip above the list; without one it is the whole page and scrolls by itself. Null = nothing there.
- `Draw` runs only while the page is on screen: `ShellPart.Numbers` is a new sample, `Settings` a changed choice, `Bar` the page's `Redraw()`. Write into the elements you made; never build them again on a sample. Compare before you write.
- `Hidden` = the page left: stop what moves. `Focus` = where the keyboard goes on a page with no table.
- `Ask(body)` draws the inside of a question whose `Body` is your own `AskBody` class. The frame, the title, the buttons, the keys and the way back to where the keyboard was are the window's. Put the first box in focus with its `Loaded`.
- Examples: `ProcessesView` (a strip above the table) and `SettingsView` (a whole page).

## What a page has

`Page` is your Core class, `Shell` the shell, `Ui` the parts:

| Call | What it is |
|---|---|
| `Ui.T(words, size, ink, semi, wrap)` | words; numbers on a page use the same call |
| `Ui.G(glyph)` / `Ui.Line(path, size, ink)` | a caption glyph / a 16 x 16 line drawing (a page's `Icon`, a command's icon) |
| `Ui.Pill(words, id, act, danger, height, primary)` | a button with words |
| `Ui.Round(glyph, name, id, act, size, font)` | a button with a glyph; it needs a name |
| `Ui.Check(words, id, on, set)` / `Ui.Switch(name, id, on, set)` | a tick / a switch; move them with `.Checked` |
| `Ui.Bare(hint)` | a text box with no frame; its plate is yours |
| `Ui.Hair()` | a hair line |
| `Ui.B(key, opacity)` | a theme brush by its `LvBar*` name |
| `Ui.Anchor(owner, element)` | the menu with that owner hangs under this element |
| `TaskUi.Named(element, name, id, tip)` | the screen reader's name and the test's id (`taskmgr.<page>.<thing>`) |
| `TaskUi.Live(element, words)` | says new words to a screen reader |

- Do something: `_ = Shell.PickAsync("id")` reaches your page's `DoAsync`; the answer lands on the row or the note line. Never call a feature from a drawing file.
- Open a menu: `Shell.ShowMenu(owner, items)`, after `Ui.Anchor(owner, button)`.
- Colour: `Ui.B` only, so both themes work with no code of yours. No colour literals. The one accent is `OwnedInk.AccentKey`, for what is on.
- Size: rows 32, page padding 8, cards radius 8, words 13 and 12, titles from the shell. The minimum window is 560 x 420: a page must stand at 480 wide.

## The rules that keep it light

- A page has one table. Rows are used again; a sample writes into the cells that changed. Nothing is sampled or drawn while the window is hidden or minimised.
- The order stands still while the pointer is over the list, a menu is open or a row asks a question. Do not sort in your page.
- A drawing (a graph) redraws on `Numbers`, not on a timer.
- Anything that moves goes through `LevitateMotion`, which reads "Animation effects".
- Classes that Windows calls (a `Control`, a peer, an element factory) are `partial`, and so is a class they are nested in: the app ships compiled ahead of time. No `XamlReader`.
- Log a count or a state, never a name, a path or a title.

## The files

| File | What is in it |
|---|---|
| `TaskMgrSurface.cs` | the window: open, close, place, on top, minimise |
| `TaskMgrSurface.Host.cs` | the one place `TaskShellHost` is made; `Admin` and `SetUpAdmin` are set there |
| `TaskMgrSurface.Shell.cs` | header, rail, page, command bar, notes, states, foot, keys |
| `TaskMgrSurface.Menu.cs` / `.Ask.cs` | menus / questions, Run new task, Select columns |
| `TaskTableView.cs` | the one table |
| `TaskPageView.cs` / `TaskUi.cs` | what a drawing file is made from / the parts |
| `RunFileBox.cs` | Browse, in Run new task |

## Test it

`TaskRun` starts a test instance and opens the window; everything that would end or change a process there is a dry run. `r.Click("taskmgr.rail.jobs")` opens the page. Filter: `FullyQualifiedName~UiTests.TaskManager`. They open windows, so they run in the cloud.

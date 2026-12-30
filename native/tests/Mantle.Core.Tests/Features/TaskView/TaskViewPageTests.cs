using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.Switcher;
using Mantle.Core.Features.TaskView;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskView;

// lane n-taskview: the Task View page without a window (ui/taskview/taskview.js), its list and its rules.
public class TaskViewPageTests
{
    const string D1 = "11111111-1111-1111-1111-111111111111", D2 = "22222222-2222-2222-2222-222222222222", D3 = "33333333-3333-3333-3333-333333333333";
    const double W = 1920, H = 1080;

    static TaskViewWindow Win(int i, string? title = null, bool min = false, bool hung = false) => new($"{100 + i}", title ?? $"Window {i}", min, hung, D1);
    static TaskViewDesks Two(bool write = true, string? why = null) => new(true, null, write, why, D1,
        new[] { new TaskViewDesk(D1, "Desktop 1", false), new TaskViewDesk(D2, "School", true) });
    static TaskViewList L(int n, TaskViewDesks? d = null, params TaskViewOther[] others) =>
        new(Enumerable.Range(1, n).Select(i => Win(i)).ToArray(), d ?? Two(), others, null);
    static TaskViewPage Page(TaskViewList l, string? why = null, double w = W, double h = H)
    {
        var p = new TaskViewPage();
        p.Open(1, l, why, w, h);
        return p;
    }
    static TaskViewAsk? Key(TaskViewPage p, string key, bool ctrl = false) { p.Key(key, ctrl, false, out var a); return a; }
    static void Type(TaskViewPage p, string s) { foreach (char c in s) Key(p, c.ToString()); }

    /* ---- keys ---------------------------------------------------------------------------------- */

    [Fact]
    public void It_opens_on_the_first_window_and_the_keys_move_open_and_close()
    {
        var p = Page(L(6));
        Assert.Equal("101", p.SelectedHwnd);
        Key(p, "ArrowRight");
        Assert.Equal("102", p.SelectedHwnd);
        Key(p, "End");
        Assert.Equal("106", p.SelectedHwnd);
        Key(p, "Home");
        Assert.Equal(new TaskViewAsk("activate", Hwnd: "101"), Key(p, "Enter"));
        Assert.Equal(new TaskViewAsk("close", Hwnd: "101"), Key(p, "Delete", ctrl: true));
        Assert.Null(Key(p, "Delete"));                              // Delete alone never closes a window
        Assert.Equal(new TaskViewAsk("dismiss", Why: "esc"), Key(p, "Escape"));
    }

    [Fact]
    public void Up_from_the_first_row_and_Tab_go_to_the_desktops_and_back()
    {
        var p = Page(L(6));
        Key(p, "ArrowUp");
        Assert.True(p.InStrip);
        Assert.True(p.Desks()[0].Focused);
        Assert.DoesNotContain(p.Tiles(), t => t.Selected);          // one place at a time shows the choice
        Key(p, "ArrowDown");
        Assert.False(p.InStrip);
        Key(p, "Tab"); Key(p, "ArrowRight");
        Assert.True(p.Desks()[1].Focused);
        Assert.Equal(new TaskViewAsk("desk", "switch", Desktop: D2), Key(p, "Enter"));
        Key(p, "Tab");
        Assert.False(p.InStrip);
    }

    [Fact]
    public void The_plus_is_the_last_stop_and_only_when_desktops_can_be_changed()
    {
        var p = Page(L(2));
        Key(p, "Tab"); Key(p, "ArrowRight"); Key(p, "ArrowRight"); Key(p, "ArrowRight");
        Assert.True(p.AddFocused);
        Assert.Equal(new TaskViewAsk("desk", "create"), Key(p, "Enter"));
        var off = Page(L(2, Two(false, "this Windows build is not known")));
        Key(off, "Tab"); Key(off, "ArrowRight"); Key(off, "ArrowRight");
        Assert.False(off.ShowAdd);
        Assert.True(off.Desks()[1].Focused);
        Assert.Null(Key(off, "Delete"));
        Key(off, "F2");
        Assert.Null(off.Renaming);
        Assert.Equal("Switching, adding, removing and renaming desktops is off: this Windows build is not known", off.StripWords);
        Assert.True(off.StripWarn);
    }

    [Fact]
    public void The_last_desktop_cannot_be_removed_and_others_can()
    {
        var one = Page(L(1, new TaskViewDesks(true, null, true, null, D1, new[] { new TaskViewDesk(D1, "Desktop 1", false) })));
        Key(one, "Tab");
        Assert.Null(Key(one, "Delete"));
        Assert.False(one.Desks()[0].CanRemove);
        var two = Page(L(1));
        Key(two, "Tab"); Key(two, "ArrowRight");
        Assert.Equal(new TaskViewAsk("desk", "remove", Desktop: D2), Key(two, "Delete"));
    }

    [Fact]
    public void Tab_with_no_desktops_stays_on_the_windows()
    {
        var p = Page(L(2, new TaskViewDesks(false, "Windows did not answer", false, null, null, Array.Empty<TaskViewDesk>())));
        Assert.True(p.Key("Tab", false, false, out _));
        Assert.False(p.InStrip);
        Assert.Equal("Desktops are unavailable: Windows did not answer", p.StripWords);
    }

    /* ---- the filter ---------------------------------------------------------------------------- */

    [Fact]
    public void Typing_filters_by_title_and_program_and_backspace_undoes_it()
    {
        var p = Page(new TaskViewList(new[] { Win(1, "Essay"), Win(2, "Inbox"), Win(3, "Notes") }, Two(), Array.Empty<TaskViewOther>(), null));
        p.Apps(new Dictionary<string, string> { ["102"] = "Mail" });
        Assert.Equal("3 windows", p.CountWords);
        Key(p, " ");
        Assert.Equal("", p.Query);                                  // a space starts nothing
        Type(p, "mai");
        Assert.Equal("102", p.SelectedHwnd);
        Assert.Equal("1 of 3", p.CountWords);
        Type(p, "x");
        Assert.Equal("No window matches \"maix\"", p.EmptyWords);
        Assert.Null(Key(p, "Enter"));
        Key(p, "Backspace");
        Assert.Equal("mai", p.Query);
        Key(p, "Backspace", ctrl: true);
        Assert.Equal("", p.Query);
        Assert.Equal("", p.EmptyWords);
        Assert.False(p.Key("a", true, false, out _));               // a shortcut is not typing
        Assert.False(p.Key("a", false, true, out _));
    }

    [Fact]
    public void Backspace_takes_a_whole_character()
    {
        var p = Page(L(1));
        Key(p, "a"); Key(p, "\U0001F600");
        Assert.Equal("a\U0001F600", p.Query);
        Key(p, "Backspace");
        Assert.Equal("a", p.Query);
    }

    /* ---- a changed list ------------------------------------------------------------------------- */

    [Fact]
    public void A_fresh_list_keeps_the_chosen_window_and_a_closed_one_hands_the_choice_to_its_place()
    {
        var p = Page(L(4));
        Key(p, "ArrowRight"); Key(p, "ArrowRight");
        p.Update(new TaskViewList(new[] { Win(3), Win(1), Win(2) }, Two(), Array.Empty<TaskViewOther>(), null));
        Assert.Equal("103", p.SelectedHwnd);
        p.Update(new TaskViewList(new[] { Win(1), Win(2) }, Two(), Array.Empty<TaskViewOther>(), null));
        Assert.Equal("101", p.SelectedHwnd);
        p.Update(new TaskViewList(Array.Empty<TaskViewWindow>(), Two(), Array.Empty<TaskViewOther>(), null));
        Assert.Null(p.SelectedHwnd);
        Assert.Equal("No windows open on this desktop. Pick another desktop above.", p.EmptyWords);
    }

    [Fact]
    public void Nothing_of_a_closed_session_stays()
    {
        var p = Page(L(4));
        Type(p, "win");
        p.Close();
        Assert.Empty(p.Tiles());
        Assert.Empty(p.Desks());
        Assert.Equal("", p.Query);
        Assert.False(p.Key("Enter", false, false, out _));
        Assert.Null(p.Activate(0));
    }

    [Fact]
    public void A_list_that_could_not_be_read_says_so()
    {
        var p = Page(TaskViewList.Failed("it is restarting"), "it is restarting");
        Assert.Equal("The window list could not be read: it is restarting", p.EmptyWords);
        Assert.Equal("Desktops are unavailable: it is restarting", p.StripWords);
        Assert.Equal("", p.CountWords);
    }

    /* ---- desktops -------------------------------------------------------------------------------- */

    [Fact]
    public void A_desktop_card_counts_its_windows_and_names_them_in_its_tip()
    {
        var p = Page(L(12, null, new TaskViewOther("9", "Essay", D2)));
        var (here, there) = (p.Desks()[0], p.Desks()[1]);
        Assert.Equal((true, 8, "12 windows", "Desktop 1 (this desktop)"), (here.Current, here.Mini, here.Meta, here.Tip));
        Assert.Equal((false, 1, "1 window", "School\nEssay"), (there.Current, there.Mini, there.Meta, there.Tip));
    }

    [Fact]
    public void A_click_waits_so_a_double_click_renames_instead_of_switching()
    {
        var p = Page(L(2));
        Assert.True(p.ClickDesk(D2));
        Assert.Equal(new TaskViewAsk("desk", "switch", Desktop: D2), p.DeskClickDue());
        p.Answered(new TaskViewAsk("desk", "switch"), false);
        p.ClickDesk(D2);
        p.DoubleClickDesk(D2);
        Assert.Null(p.DeskClickDue());
        Assert.Equal(D2, p.Renaming);
        Assert.Equal(("School", "School"), p.RenameBox);
        Assert.False(p.Key("a", false, false, out _));              // every key is the name box's
        Assert.Equal(new TaskViewAsk("desk", "rename", Desktop: D2, Name: "Club"), p.FinishRename(true, "  Club "));
        Assert.Null(p.Renaming);
    }

    [Fact]
    public void Escape_leaves_the_name_and_a_plain_desktop_starts_with_an_empty_box()
    {
        var p = Page(L(2));
        p.StartRename(D1);
        Assert.Equal(("", "Desktop 1"), p.RenameBox);
        Assert.Null(p.FinishRename(false, "x"));
        Assert.Null(p.FinishRename(true, "late focus loss"));
    }

    [Fact]
    public void One_desktop_change_at_a_time()
    {
        var p = Page(L(2));
        var ask = p.Create();
        Assert.NotNull(ask);
        Assert.Null(p.Remove(D2));
        p.Answered(ask!, false);
        Assert.NotNull(p.Remove(D2));
    }

    /* ---- the drag -------------------------------------------------------------------------------- */

    [Fact]
    public void A_tile_dropped_on_another_desktop_moves_there()
    {
        var p = Page(L(3));
        p.Press(1, 100, 100);
        Assert.False(p.DragTo(104, 103, null, false));              // not yet a drag
        Assert.True(p.DragTo(105, 103, null, false));
        Assert.Equal("Window 2", p.DragTitle);
        Assert.True(p.Tiles()[1].Dragging);
        Assert.False(p.DragTo(200, 50, D1, false));                 // the desktop it is on is no target
        Assert.True(p.DragTo(300, 50, D2, false));
        Assert.True(p.Desks()[1].DropTarget);
        Assert.Equal(new TaskViewAsk("desk", "move", "102", D2), p.Release());
        Assert.Null(p.ClickTile(1));                                // the click that ends a drag switches to nothing
        Assert.NotNull(p.ClickTile(1));
    }

    [Fact]
    public void A_tile_dropped_on_the_plus_gets_a_new_desktop()
    {
        var p = Page(L(3));
        p.Press(0, 0, 0);
        p.DragTo(50, 0, null, true);
        Assert.True(p.AddDropTarget);
        var ask = p.Release()!;
        Assert.Equal(("create", "101"), (ask.Op, ask.ThenMove));
        Assert.Equal(new TaskViewAsk("desk", "move", "101", D3), p.Answered(ask, true, L(3), D3));
    }

    [Fact]
    public void A_drop_elsewhere_a_lost_mouse_or_unchangeable_desktops_move_nothing()
    {
        var p = Page(L(3));
        p.Press(0, 0, 0); p.DragTo(50, 0, D2, false); p.DragTo(60, 300, null, false);
        Assert.Null(p.Release());
        Assert.Null(p.ClickEmpty());
        p.Press(0, 0, 0); p.DragTo(50, 0, D2, false); p.CancelDrag();
        Assert.Null(p.Release());
        Assert.Equal(new TaskViewAsk("dismiss", Why: "click-away"), p.ClickEmpty());
        var off = Page(L(3, Two(false, "no")));
        off.Press(0, 0, 0);
        Assert.False(off.DragTo(500, 0, D2, false));
        Assert.Null(off.Release());
        Assert.NotNull(off.ClickTile(0));                           // still a click
    }

    /// Each end of a drag has its own words for the log; none holds a title or a desktop's name.
    [Fact]
    public void How_a_drag_ended_is_known_and_a_drop_during_another_change_is_refused_in_words()
    {
        var p = Page(L(3));
        p.Press(0, 0, 0); p.DragTo(50, 0, null, false); p.Release();
        Assert.Equal("let go on nothing", p.DragEnd);
        p.Press(0, 0, 0); p.DragTo(50, 0, D2, false); p.CancelDrag();
        Assert.Equal("called off", p.DragEnd);
        p.Press(0, 0, 0);
        Assert.Equal("", p.DragEnd);                                // a press that never became a drag has no end
        p.CancelDrag();
        Assert.Equal("", p.DragEnd);
        p.Press(2, 0, 0); p.DragTo(50, 0, D2, false); p.Update(L(2));
        Assert.Equal("its window left the list", p.DragEnd);
        Assert.Null(p.Release());
        p.Press(0, 0, 0); p.DragTo(50, 0, D2, false);
        var ask = p.Release()!;
        Assert.Equal("let go on another desktop", p.DragEnd);
        p.Press(0, 0, 0); p.DragTo(50, 0, D2, false);
        Assert.Null(p.Release());                                   // the first move is still on its way
        Assert.Equal("let go on another desktop, refused: " + TaskViewPage.DropBusy, p.DragEnd);
        p.Answered(ask, true, L(2), null);
        p.Press(0, 0, 0); p.DragTo(50, 0, null, true);
        Assert.Equal("create", p.Release()!.Op);
        Assert.Equal("let go on the +", p.DragEnd);
    }

    /* ---- many windows, pictures ------------------------------------------------------------------ */

    [Fact]
    public void The_wheel_scrolls_whole_rows_and_the_choice_stays_on_screen()
    {
        var p = Page(L(80), w: 1280, h: 720);
        Assert.True(p.Grid.Scrolls);
        Assert.StartsWith($"Rows 1-{p.Grid.VisibleRows} of {p.Grid.Rows} (", p.ScrollWords, StringComparison.Ordinal);
        Assert.False(p.Wheel(false));
        Assert.True(p.Wheel(true));
        Assert.Equal(1, p.FirstRow);
        Assert.Contains(p.Tiles(), t => t.Selected);
        for (int i = 0; i < 99; i++) p.Wheel(true);
        Assert.Equal(p.Grid.Rows - p.Grid.VisibleRows, p.FirstRow);
        for (int i = 0; i < 99; i++) p.Wheel(false);
        Assert.Contains(p.Tiles(), t => t.Selected);
        Assert.Equal("", Page(L(3)).ScrollWords);
    }

    [Fact]
    public void A_picture_reason_is_on_its_tile_and_one_that_three_share_is_said_once()
    {
        var p = Page(new TaskViewList(new[] { Win(1), Win(2, min: true), Win(3), Win(4), Win(5) }, Two(), Array.Empty<TaskViewOther>(), null));
        p.Pictures(new Dictionary<string, TaskViewPicture> { ["101"] = new(false, "it is protected"), ["103"] = new(true) });
        Assert.Equal(("No preview: it is protected", true), (p.Tiles()[0].Words, p.Tiles()[0].Warn));
        Assert.Equal(("Minimized", false), (p.Tiles()[1].Words, p.Tiles()[1].Warn));
        Assert.Equal("", p.Tiles()[2].Words);
        Assert.Empty(p.FootWarnings());
        p.Pictures(new[] { "103", "104", "105" }.ToDictionary(k => k, _ => new TaskViewPicture(false, "no memory")));
        Assert.Equal("No preview", p.Tiles()[2].Words);
        Assert.Equal("No preview: it is protected", p.Tiles()[0].Words);
        Assert.Equal(new[] { "No preview for 3 windows: no memory" }, p.FootWarnings());
        p.Pictures(Array.Empty<KeyValuePair<string, TaskViewPicture>>(), "the desktop composer is off");
        Assert.Equal("No live previews: the desktop composer is off", p.FootWarnings()[0]);
    }

    [Fact]
    public void An_ask_carries_only_what_it_has()
    {
        Assert.Equal("{\"seq\":4,\"op\":\"rename\",\"desktop\":\"d\",\"name\":\"\"}", new TaskViewAsk("desk", "rename", Desktop: "d", Name: "").Args(4).ToJsonString());
        Assert.Equal("{\"seq\":4,\"why\":\"esc\"}", new TaskViewAsk("dismiss", Why: "esc").Args(4).ToJsonString());
    }

    /* ---- the list -------------------------------------------------------------------------------- */

    static TaskViewList Parse(string json) => TaskViewList.Parse(JsonDocument.Parse(json).RootElement);

    [Fact]
    public void The_list_is_read_whole_and_wrong_parts_are_absent()
    {
        var l = Parse("{\"list\":[{\"hwnd\":5,\"title\":\"A\",\"minimized\":true,\"hung\":true,\"desktop\":\"d\"},{\"title\":\"no id\"},7],"
            + "\"desktops\":{\"ok\":true,\"canWrite\":true,\"current\":\"d\",\"list\":[{\"id\":\"d\",\"name\":\"\"},{\"id\":\"e\",\"name\":\"Club\",\"named\":true}]},"
            + "\"others\":[{\"hwnd\":\"6\",\"title\":\"B\",\"desktop\":\"e\"}],\"mon\":[-1920,0,0,1080]}");
        Assert.Equal(new TaskViewWindow("5", "A", true, true, "d"), Assert.Single(l.Windows));
        Assert.Equal(new[] { new TaskViewDesk("d", "Desktop 1", false), new TaskViewDesk("e", "Club", true) }, l.Desktops!.List);
        Assert.Equal(new TaskViewOther("6", "B", "e"), Assert.Single(l.Others));
        Assert.Equal(new PhysRect(-1920, 0, 1920, 1080), l.Monitor);
        foreach (var bad in new[] { "[]", "null", "{\"list\":5,\"desktops\":[],\"mon\":[1,2,3]}", "{\"mon\":[0,0,0,0]}" })
        {
            var e = Parse(bad);
            Assert.Empty(e.Windows); Assert.Null(e.Desktops); Assert.Null(e.Monitor);
        }
    }

    [Fact]
    public void The_key_changes_with_anything_a_person_can_see()
    {
        string Of(string s) => Parse(s).Key();
        string a = Of("{\"list\":[{\"hwnd\":\"1\",\"title\":\"A\"}]}");
        Assert.Equal(a, Of("{\"list\":[{\"hwnd\":\"1\",\"title\":\"A\"}],\"ms\":{\"windows\":3},\"mon\":[0,0,9,9]}"));
        Assert.NotEqual(a, Of("{\"list\":[{\"hwnd\":\"1\",\"title\":\"B\"}]}"));
        Assert.NotEqual(a, Of("{\"list\":[{\"hwnd\":\"1\",\"title\":\"A\",\"minimized\":true}]}"));
        Assert.NotEqual(a, Of("{\"list\":[{\"hwnd\":\"1\",\"title\":\"A\"}],\"others\":[{\"hwnd\":\"2\",\"title\":\"\"}]}"));
        Assert.NotEqual(Of("{\"list\":[{\"hwnd\":\"1\",\"title\":\"1:2;\"}]}"), Of("{\"list\":[{\"hwnd\":\"1\",\"title\":\"\"},{\"hwnd\":\"2\",\"title\":\"\"}]}"));
    }

    /* ---- the rules -------------------------------------------------------------------------------- */

    static readonly PhysRect Main = new(0, 0, 1920, 1080), Left = new(-2560, 0, 2560, 1440);

    [Fact]
    public void It_opens_on_the_display_the_helper_named_else_where_the_mouse_is()
    {
        var both = new[] { Main, Left };
        Assert.Equal(1, TaskViewRules.DisplayFor(Left, 5, 5, both));
        Assert.Equal(1, TaskViewRules.DisplayFor(null, -5, 5, both));
        Assert.Equal(0, TaskViewRules.DisplayFor(null, 5000, 5000, both));
        Assert.Equal(1, TaskViewRules.DisplayFor(new PhysRect(-9000, 0, 100, 100), 5, 5, both));
        Assert.Equal(-1, TaskViewRules.DisplayFor(null, 0, 0, Array.Empty<PhysRect>()));
    }

    [Fact]
    public void A_lost_keyboard_ends_it_only_when_the_user_went_elsewhere()
    {
        TaskViewBlur B(TaskViewFront? f, bool retook = false, bool have = false) => TaskViewRules.Blur(have, f, 7, Main, retook);
        Assert.Equal(TaskViewBlur.Ignore, B(new(9, false, Main), have: true));
        Assert.Equal(TaskViewBlur.Ignore, B(new(7, true, Main)));
        Assert.Equal(TaskViewBlur.EndMantle, B(new(9, true, Main)));
        Assert.Equal(TaskViewBlur.EndOtherScreen, B(new(9, false, Left)));
        Assert.Equal(TaskViewBlur.TakeBack, B(new(9, false, new PhysRect(100, 100, 300, 300))));
        Assert.Equal(TaskViewBlur.StayWithout, B(new(9, false, null), retook: true));
        Assert.Equal(TaskViewBlur.TakeBack, B(null));
    }

    static readonly (TaskViewFront? F, bool Retook, TaskViewBlur After)[] Fronts =
    {
        (new(9, false, Main), false, TaskViewBlur.TakeBack), (new(9, false, Main), true, TaskViewBlur.StayWithout), (null, false, TaskViewBlur.TakeBack),
        (new(9, true, Main), false, TaskViewBlur.EndMantle), (new(9, false, Left), false, TaskViewBlur.EndOtherScreen),
    };

    [Fact]
    public void While_a_switch_is_under_way_no_front_ends_it_or_takes_the_keyboard_back()
    {
        foreach (var (f, retook, after) in Fronts)
        {
            Assert.Equal(TaskViewBlur.Ignore, TaskViewRules.Blur(false, f, 7, Main, retook, switching: true));
            Assert.Equal(after, TaskViewRules.Blur(false, f, 7, Main, retook));
        }
    }

    [Fact]
    public void The_window_a_switch_was_for_in_front_after_all_ends_it()
    {
        foreach (var (f, retook, _) in Fronts)
        {
            Assert.Equal(TaskViewBlur.EndSwitched, TaskViewRules.Blur(false, f, 7, Main, retook, asked: true));
            Assert.Equal(TaskViewBlur.Ignore, TaskViewRules.Blur(true, f, 7, Main, retook, asked: true));
            Assert.Equal(TaskViewBlur.Ignore, TaskViewRules.Blur(false, f, 7, Main, retook, switching: true, asked: true));
        }
    }

    [Fact]
    public void The_words_for_an_old_list_and_a_window_still_open()
    {
        Assert.Equal("These are the windows from 8 s ago: the current list could not be read (it is restarting). Some may have closed.", TaskViewRules.OldListWords(8100, "it is restarting"));
        Assert.StartsWith("\"That window\" is still open.", TaskViewRules.StillOpenWords(""), StringComparison.Ordinal);
    }

    [Fact]
    public void The_opened_line_has_numbers_and_no_title()
    {
        var s = new TaskViewSession(3, "Win+Tab") { ShownMs = 41.6, PaintedMs = 38, KeyboardMs = 12 };
        TaskViewFeature.Learn(s, JsonDocument.Parse("{\"list\":[{\"hwnd\":\"1\",\"title\":\"Essay\"}]}").RootElement);
        Assert.Equal("#3: opened (warm) via Win+Tab: painted 38 ms, shown 42 ms, keyboard 12 ms; list , 1 windows", TaskViewRules.OpenedLine(s));
        s.KeyboardWhy = "refused";
        Assert.Contains("no keyboard (refused)", TaskViewRules.OpenedLine(s), StringComparison.Ordinal);
    }
}

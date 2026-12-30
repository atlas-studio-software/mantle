using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Ocr;
using Mantle.Core.Features.Screenshot;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Screenshot;

/// <summary>Rows of the parity ledger that had no test: what is handed to the recorder, what each failure says, how long a
/// card stays after one, and what the log never holds. Same kit as the rest of the class: no screen, no clipboard.</summary>
public partial class ScreenshotFeatureTests
{
    // ---- what a selection hands on -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("area", "0", "pointer")]
    [InlineData("window", "500", "pointer")]
    [InlineData("desktop", "0", "keyboard")]
    [InlineData("monitor", "0", "keyboard")]
    public void The_recorder_gets_the_box_its_kind_its_window_and_the_way_it_was_picked(string kind, string hwnd, string via) => T(async k =>
    {
        await k.Up();
        await k.Ok("record", new() { ["on"] = true });
        var b = k.Box(x: -1900, y: 40, w: 301, h: 201, record: true);
        (b["kind"], b["hwnd"], b["via"]) = (kind, hwnd, via);
        await k.Ok("commit", b);
        Assert.Equal(new PickResult(new PxRect(-1900, 40, 301, 201), kind, long.Parse(hwnd), via), Assert.Single(k.Rec!.Started));
    }, before: k => k.Rec = new Recorder());

    [Fact]
    public void A_selection_with_no_window_in_it_records_the_box_and_never_an_old_window() => T(async k =>
    {
        await k.Up();
        await k.Ok("record", new() { ["on"] = true });
        var b = k.Box(record: true);
        b.Remove("hwnd"); b.Remove("kind"); b.Remove("via");
        await k.Ok("commit", b);
        Assert.Equal(new PickResult(new PxRect(100, 50, 400, 300), "area", 0, "pointer"), Assert.Single(k.Rec!.Started));
    }, before: k => k.Rec = new Recorder());

    [Fact]
    public void Record_can_be_on_from_the_start_and_says_why_when_it_cannot() => T(async k =>
    {
        await k.Ok("start", new() { ["record"] = true });
        Assert.Equal((true, true, (string?)null), (k.Last<ShotFrame>(Shot.FrameEvent).Record.On, k.Last<ShotFrame>(Shot.FrameEvent).Record.Available, k.Last<ShotFrame>(Shot.FrameEvent).Record.Why));
        await k.Ok("cancel", new() { ["seq"] = k.Seq });
        k.Rec!.Available = false; k.Rec.Why = "Screen recording is off in the tray";
        int grabs = k.Verb("shot.grab").Count;
        Assert.Equal("Screen recording is off in the tray", await k.No("start", new() { ["record"] = true }));
        k.Rec.Available = true; k.Rec.Active = true;
        Assert.Contains("already running", await k.No("start", new() { ["record"] = true }));
        Assert.Equal(grabs, k.Verb("shot.grab").Count);   // neither read the screens for nothing
        Assert.Empty(k.Rec.Stopped);
    }, before: k => k.Rec = new Recorder());

    // ---- failures ----------------------------------------------------------------------------------------------------

    [Fact]
    public void A_grab_with_no_screen_in_it_is_a_card_in_plain_words() => T(async k =>
    {
        Assert.Equal(ShotWords.NoScreens, await k.No("start"));
        Assert.Equal(("note", "Screenshot not taken", ShotWords.NoScreens), (k.Card.Kind, k.Card.Title, k.Card.Warn));
        Assert.Empty(k.Sent<ShotFrame>(Shot.FrameEvent));
        Assert.Single(k.Verb("shot.release"));
    }, before: k => k.R.Platform.Answer("shot.grab", """{"grab":7,"monitors":[],"windows":[]}"""));

    [Theory]
    [InlineData("shot.grab: the frame folder could not be made (UnauthorizedAccessException: Access to the path 'C:\\t\\mantle-shot' is denied.)", "Windows did not let Mantle read the screen: try again")]
    [InlineData("shot.grab: the desktop is 20000x3000 physical pixels, more than the 40000000 a freeze-frame may hold", "Your screens are too big to capture together")]
    [InlineData("shot.grab: a 1920x1080 frame could not be allocated (Win32 error 8)", "There was not enough memory for a picture this big")]
    public void A_screen_that_cannot_be_read_says_why_without_blaming_the_Screenshots_folder(string raw, string words) => T(k =>
    {
        k.R.Platform.Handle("shot.grab", _ => PlatformReply.Fail(PlatformOutcome.Failed, raw));
        k.Press();
        Assert.Equal(("Screenshot not taken", words), (k.Card.Title, k.Card.Warn));
        Assert.Equal("the screen could not be captured", k.End.Why);
        return Task.CompletedTask;
    });

    [Fact]
    public void A_save_nobody_answers_and_a_file_that_does_not_open_stay_6_s_and_can_be_tried_again() => T(async k =>
    {
        await k.Up();
        await k.Ok("commit", k.Box());
        k.R.Platform.Handle("shot.save", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "sidecar \"shot.save\" timed out after 10000 ms"));
        Assert.Equal("Mantle took too long to answer: take it again", await k.No("cardSave", k.S()));
        Assert.Equal(("Screenshot copied", "Not saved: Mantle took too long to answer: take it again", "Try again", true, 6000), (k.Card.Title, k.Card.Warn, k.Card.SaveLabel, k.Card.CanSave, k.Card.LifeMs));

        Directory.CreateDirectory(k.Tmp);
        var file = Path.Combine(k.Tmp, "a.png");
        File.WriteAllText(file, "x");
        k.R.Platform.Answer("shot.save", $$$"""{"path":{{{JsonValue.Create(file)!.ToJsonString()}}},"name":"a.png","w":400,"h":300,"bytes":10,"ms":{"encode":1,"total":2}}""");
        await k.Ok("cardSave", k.S());
        Assert.Equal((null, 4000), (k.Card.Warn, k.Card.LifeMs));
        k.OpenFails = "no app opens it";
        await k.No("cardOpen", k.S());
        Assert.Equal(("Not opened: no app opens it", 6000), (k.Card.Warn, k.Card.LifeMs));
        k.OpenFails = null;
        await k.Ok("cardOpen", k.S());
    });

    [Fact]
    public void While_Try_again_saves_the_card_no_longer_says_Not_saved() => T(async k =>
    {
        await k.Up();
        await k.Ok("commit", k.Box());
        k.R.Platform.Handle("shot.save", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "sidecar \"shot.save\" timed out after 10000 ms"));
        await k.No("cardSave", k.S());
        Assert.StartsWith("Not saved: ", k.Card.Warn);

        string? during = "nobody asked";
        bool canSave = false;
        k.R.Platform.Handle("shot.save", _ => { (during, canSave) = (k.Card.Warn, k.Card.CanSave); return PlatformReply.Fail(PlatformOutcome.TimedOut, "sidecar \"shot.save\" timed out after 10000 ms"); });
        await k.No("cardSave", k.S());
        Assert.Equal((null, true), (during, canSave));                 // the save is under way: the last try's words are gone, its button is not
        Assert.StartsWith("Not saved: ", k.Card.Warn);                 // and this try failed too, which is said again
        Assert.Equal("Try again", k.Card.SaveLabel);
    });

    [Theory]
    [InlineData(0, false, false, false, 0, null)]                                                       // no window had it
    [InlineData(900, true, true, false, 900, null)]
    [InlineData(900, false, false, false, 0, "the window that had it is closed")]
    [InlineData(900, true, false, false, 0, "the window that had it is not on the screen any more")]    // a pop-up the capture put away
    [InlineData(900, true, true, true, 0, "the window that had it is not on the screen any more")]      // parked, or on another desktop
    public void The_keyboard_goes_back_only_to_a_window_a_person_can_see(long prev, bool exists, bool visible, bool cloaked, long to, string? why) =>
        Assert.Equal((to, why), ShotWords.GiveBack(prev, exists, visible, cloaked));

    [Fact]
    public void A_recording_that_does_not_stop_on_the_chord_says_so_on_a_card() => T(async k =>
    {
        k.Rec!.Active = true;
        k.Rec.RefuseStop = "the recorder is busy";
        Assert.Equal("The recorder is busy", ShotWords.Cap(await k.No("start")));
        Assert.Equal(("note", "Recording not stopped", "The recorder is busy"), (k.Card.Kind, k.Card.Title, k.Card.Warn));
        Assert.False(k.R.Logged("stopped the screen recording"));
        Assert.Empty(k.Verb("shot.grab"));                             // and it is not a screenshot either
        k.Rec.RefuseStop = null;
        await k.Ok("start");
        Assert.True(k.R.Logged("stopped the screen recording"));
    }, before: k => k.Rec = new Recorder());

    [Fact]
    public void A_buttons_press_for_an_older_card_or_one_with_no_picture_is_refused_and_does_nothing() => T(async k =>
    {
        await k.Up();
        await k.Ok("commit", k.Box());
        foreach (var c in new[] { "cardSave", "cardOpen", "cardFolder", "cardCopyPath", "cardDismiss" })
            Assert.Equal(c is "cardSave" or "cardDismiss" ? ShotWords.NotOnCard : ShotWords.NothingSaved, await k.No(c, new() { ["seq"] = k.Card.Seq + 5 }));
        Assert.Empty(k.Verb("shot.save"));
        Assert.Empty(k.Verb("shot.release"));             // the card that is up still has its picture

        k.R.Platform.Answer("shot.ocr", """{"lines":[],"language":"en-US","ms":{"total":3}}""");
        await k.Up();
        await k.Ok("commit", k.Box(Shot.Text));
        Assert.Equal("text", k.Card.Kind);
        Assert.Equal(ShotWords.FrameGone, await k.No("cardSave", k.S()));
        Assert.Empty(k.Verb("shot.save"));
    });

    [Fact]
    public void A_double_click_on_Save_writes_one_file() => T(async k =>
    {
        await k.Up();
        await k.Ok("commit", k.Box());
        var both = await Task.WhenAll(k.Call("cardSave", k.S()), k.Call("cardSave", k.S()));
        Assert.All(both, r => Assert.True(r.Ok, r.Error));
        await k.Ok("cardSave", k.S());                    // and a third, after it is saved
        Assert.Single(k.Verb("shot.save"));
    });

    // ---- where saves go ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("""{"path":"C:\\pics\\Shots","source":"known folder"}""", "saves go to Windows' Screenshots folder")]
    [InlineData("""{"path":"C:\\pics\\Shots","source":"fallback","reason":"Pictures, because Windows named no Screenshots folder"}""", "saves go to a path (Pictures, because Windows named no Screenshots folder)")]
    [InlineData("{}", "saves will fail: ")]
    [InlineData(null, "the Screenshots folder could not be read (no answer); saves will say so")]
    public void Where_saves_go_is_in_the_log_at_start_without_the_folders_path(string? reply, string line) => T(k =>
    {
        Assert.True(k.R.Logged(line), string.Join("\n", k.R.Lines));
        Assert.False(k.R.Logged(@"C:\pics"));
        Assert.True(k.Piece.Ok);                          // a folder that cannot be read never takes the keys away
        return Task.CompletedTask;
    }, before: k =>
    {
        if (reply != null) k.R.Platform.Answer("shot.folder", reply);
        else k.R.Platform.Handle("shot.folder", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no answer"));
    });

    // ---- the log -----------------------------------------------------------------------------------------------------

    [Fact]
    public void The_log_never_holds_a_path_a_file_name_or_the_words_that_were_read() => T(async k =>
    {
        Directory.CreateDirectory(k.Tmp);
        var file = Path.Combine(k.Tmp, "Screenshot 2026-11-07 120000.png");
        File.WriteAllBytes(file, [1]);                    // Open and Show in folder ask whether it is still there
        k.R.Platform.Answer("shot.save", new JsonObject { ["path"] = file, ["name"] = Path.GetFileName(file), ["w"] = 400, ["h"] = 300, ["bytes"] = 1 }.ToJsonString());
        await k.Up();
        await k.Ok("commit", k.Box());                    // copied and saved by itself
        await k.Ok("cardOpen", k.S());
        await k.Ok("cardFolder", k.S());
        await k.Ok("cardCopyPath", k.S());
        await k.Ok("cardDismiss", k.S());

        k.R.Platform.Handle("shot.save", _ => PlatformReply.Fail(PlatformOutcome.Failed, @"the file could not be written (UnauthorizedAccessException: Access to the path 'C:\pics\Shots\Screenshot 2026-11-07 120000.png' is denied.)"));
        await k.Up();
        await k.Ok("commit", k.Box());
        Assert.Contains("did not let Mantle save there", k.Card.Warn);

        k.R.Platform.Answer("shot.ocr", """{"lines":[{"text":"heron pond","words":[{"text":"heron","x":0,"y":0,"w":40,"h":12},{"text":"pond","x":46,"y":0,"w":40,"h":12}]}],"language":"en-US","ms":{"total":30}}""");
        await k.Up();
        await k.Ok("commit", k.Box(Shot.Text));
        Assert.Equal(new[] { file, "heron pond" }, k.Clip.Texts);

        Assert.Contains(k.R.Lines, l => l.Contains("copied"));
        Assert.Contains(k.R.Lines, l => l.Contains("NOT saved"));
        var bad = new Regex(@"[A-Za-z]:\\|\bShots\b|mantle-shot-unit|\.png|heron|pond|notes\.exe", RegexOptions.IgnoreCase);
        Assert.Empty(k.R.Lines.Where(l => bad.IsMatch(l)));
    }, before: k => k.Store.Put(Shot.AutoSaveKey, JsonValue.Create(true)));

    /// SHOT-011: the first capture's pages finish drawing after a second press has replaced it.
    [Fact]
    public void A_page_that_draws_an_older_capture_counts_for_nothing() => T(async k =>
    {
        k.Press();
        k.Press();
        foreach (int page in new[] { 0, 1 }) await k.Call("ready", new() { ["seq"] = 1, ["monitor"] = page, ["ms"] = 4 });
        Assert.Empty(k.Sent<ShotReveal>(Shot.RevealEvent));
        await k.Ready();
        Assert.Equal(2, k.Sent<ShotReveal>(Shot.RevealEvent).Single().Seq);
    });
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features.Player;
using Xunit;
using static Mantle.Core.Tests.PlayerKit;

namespace Mantle.Core.Tests;

public class PlayerModelTests
{
    // ---- opening ----

    [Fact]
    public async Task It_starts_with_the_saved_queue_paused_at_its_item()
    {
        var k = new PlayerKit { Queue = new([A("one"), V("two")], 1), State = new(0.4, false, 1.5) };
        await k.Start(); k.Open(60);
        Assert.Equal((1, PlayerView.Now, false), (k.M.Index, k.M.View, k.M.Playing));
        Assert.True(k.M.ShowsBigPlay);
        Assert.Equal(0, k.Count("play"));
        Assert.Contains("volume 0.4", k.Calls); Assert.Contains("speed 1.5", k.Calls);
        k.M.PlayPause();
        Assert.True(k.M.Playing); Assert.False(k.M.ShowsBigPlay);
    }

    [Fact]
    public async Task The_queue_is_saved_a_moment_after_it_changes()
    {
        var k = new PlayerKit { Queue = new([A("one"), V("two")], 1) }; await k.Start(); k.Open(60);
        int n = k.Calls.Count(c => c.StartsWith("queue ")); k.M.RemoveAt(0);
        k.Wait(0.3); Assert.Equal(n, k.Calls.Count(c => c.StartsWith("queue "))); k.Wait(0.2);
        Assert.Equal(n + 1, k.Calls.Count(c => c.StartsWith("queue "))); Assert.Contains("queue 1@0", k.Calls);
    }

    [Fact]
    public async Task What_was_asked_for_before_the_window_opened_wins_over_the_saved_queue()
    {
        var k = new PlayerKit { Queue = new([A("old")], 0) };
        k.M.Load(new([A("late")], 0, true));
        await k.Start(A("a"), A("b")); k.Open();
        Assert.Equal([A("a"), A("b"), A("late")], k.M.Items);
        Assert.True(k.M.Playing);
        Assert.Equal("Added 1 to the play queue", k.M.Toast!.Text);
    }

    [Theory]
    [InlineData(null, PlayerView.Songs)] [InlineData("videos", PlayerView.Videos)] [InlineData("albums", PlayerView.Songs)] [InlineData("now", PlayerView.Songs)] [InlineData("strange", PlayerView.Songs)]
    public async Task With_nothing_to_play_it_opens_on_the_view_it_was_left_on(string? saved, PlayerView want)
    {
        var k = await new PlayerKit { State = new(View: saved) }.Start();
        Assert.Equal(want, k.M.View); Assert.True(k.M.ShowsNothing); Assert.Equal("Mantle Player", k.M.WindowTitle);
    }

    [Fact]
    public async Task A_start_that_fails_is_said()
    {
        var k = await new PlayerKit { BootFails = new TimeoutException() }.Start();
        Assert.Equal(("Mantle Player did not start", "Mantle did not answer"), (k.M.Cant!.Title, k.M.Cant.Reason));
        Assert.False(k.M.Cant.CanOpenWith || k.M.Cant.CanShow || k.M.Cant.CanSkip);
    }

    [Fact]
    public async Task Dropped_files_replace_the_queue_and_with_shift_are_added()
    {
        var k = await new PlayerKit().Start(A("a"));
        k.M.DragOver(true); Assert.Equal("Drop to add to the play queue", k.M.DropText);
        k.M.DragOver(false); Assert.Equal("Drop to play", k.M.DropText);
        k.Opened = new(new([V("x"), V("y")], 1), null);
        await k.M.DropAsync([V("y")], false);
        Assert.Null(k.M.DropText); Assert.Equal(1, k.M.Index); Assert.Equal(PlayerView.Now, k.M.View);
        k.Opened = new(new([V("z")], 0, true), null);
        await k.M.DropAsync([V("z")], true);
        Assert.Contains("open 1 add", k.Calls); Assert.Equal(3, k.M.Items.Count); Assert.Equal(1, k.M.Index);
        await k.M.DropAsync([], false);
        Assert.Equal("Those can't be opened: drop files from a folder on this PC", k.M.Toast!.Text); Assert.True(k.M.Toast.Warn);
        k.Opened = new(null, "that file is not there any more (or it is a folder)");
        await k.M.OpenAsync([V("gone")], false);
        Assert.Equal("That file is not there any more (or it is a folder)", k.M.Toast!.Text);
        Assert.Equal(3, k.M.Items.Count);
    }

    // ---- one file ----

    [Fact]
    public async Task A_newer_pick_wins_over_a_file_that_is_still_being_read()
    {
        var k = await new PlayerKit().Start();
        k.Slow[V("slow")] = new();
        k.M.Load(new([V("slow"), V("fast")]));
        Assert.True(k.M.Loading);
        await k.M.PlayAtAsync(1); int fast = k.Token; k.Open(50);
        k.Slow[V("slow")].SetResult(new(File(V("slow")), null));
        Assert.Equal("fast", k.M.NowShown!.Title); Assert.Equal(0, k.Count("load slow"));
        k.M.EnginePosition(fast - 1, 33); k.M.EngineFailed(fast - 1, 4, null);   // the old file's last words
        Assert.Equal(0, k.M.Position); Assert.Null(k.M.Cant);
    }

    [Fact]
    public async Task A_file_that_cant_play_says_why_and_offers_the_ways_out()
    {
        var k = new PlayerKit();
        k.Put(File(V("odd"), verdict: new(PlayState.No, "Windows has no reader for its video (X)", PlayerVerdict.Way)));
        k.Files[V("gone")] = new(null, "the file is not there any more");
        await k.Start(V("odd"), V("gone"));
        Assert.Equal("Can't play odd.mp4", k.M.Cant!.Title);
        Assert.Equal("Windows has no reader for its video (X). Open it with another app, or skip to the next item.", k.M.Cant.Reason);
        Assert.True(k.M.Cant.CanOpenWith && k.M.Cant.CanShow && k.M.Cant.CanSkip);
        Assert.Equal(0, k.Count("load")); Assert.Null(k.M.Session);
        k.M.PlayPause(); Assert.Equal(0, k.Count("play"));
        await k.M.OpenWithAsync(); Assert.Contains("openwith odd", k.Calls); Assert.Equal("Pick an app in the Windows window", k.M.Toast!.Text);
        k.Shell = new(true, "opened in File Explorer: Mantle Files is off");
        await k.M.ShowInFilesAsync(); Assert.Contains("reveal odd", k.Calls); Assert.Equal("Opened in File Explorer: Mantle Files is off", k.M.Toast!.Text);
        k.Shell = new(false, null);
        await k.M.OpenWithAsync(); Assert.Equal("Open with did not open", k.M.Toast!.Text);
        k.M.Skip();
        Assert.Equal(("Can't play gone.mp4", "the file is not there any more"), (k.M.Cant!.Title, k.M.Cant.Reason));
        Assert.False(k.M.Cant.CanOpenWith || k.M.Cant.CanShow);
    }

    [Fact]
    public async Task An_error_while_playing_keeps_the_place_and_says_what_failed()
    {
        var k = await new PlayerKit().Start(V("a")); k.Open(100).At(40);
        k.M.EngineFailed(k.Token, 3, null);
        Assert.Contains("place a 40/100 now", k.Calls);
        Assert.StartsWith("Can't play a.mp4", k.M.Cant!.Title); Assert.EndsWith(PlayerVerdict.Way + ".", k.M.Cant.Reason);
        Assert.False(k.M.Cant.CanSkip); Assert.False(k.M.Playing); Assert.False(k.M.CanSeek);
    }

    [Fact]
    public async Task Without_a_sound_device_a_file_opens_once_more_without_sound_and_a_line_says_why()
    {
        var k = await new PlayerKit().Start(V("a"), A("b"));
        k.M.EngineFailed(k.Token, PlayerVerdict.NoSoundDevice, null);
        Assert.Null(k.M.Cant); Assert.True(k.M.Loading); Assert.True(k.M.ShowsPause); Assert.Equal("silent a picture", k.Calls[^1]);
        k.Open(100, new SoundTrack("One", null), new SoundTrack("Two", null));
        Assert.True(k.M.Playing); Assert.Equal(PlayerVerdict.RunsSilent, k.M.Notice); Assert.True(k.Seen.HasFlag(PlayerPart.Notice));
        Assert.False(k.M.CanSound); Assert.Equal("No speakers or headphones are connected", k.M.SoundTitle);
        k.M.DismissNotice(); Assert.Null(k.M.Notice);
        k.M.Next();
        Assert.Equal(1, k.Count("load b"));                         // the next one is tried with its sound first
        k.Open(50); Assert.Null(k.M.Notice); Assert.Equal("This file has one sound track", k.M.SoundTitle);
        k.M.EngineFailed(k.Token, PlayerVerdict.NoSoundDevice, null);
        Assert.Equal(1, k.Count("silent b")); Assert.Equal(0, k.Count("silent b picture")); Assert.Equal(1, k.Count("silent a"));
    }

    [Fact]
    public async Task A_sound_device_that_goes_while_it_plays_leaves_the_file_at_its_place()
    {
        var k = await new PlayerKit().Start(V("a")); k.Open(100).At(40);
        k.M.EngineFailed(k.Token, PlayerVerdict.NoSoundDevice, null);
        Assert.Contains("place a 40/100 now", k.Calls); Assert.False(k.M.CanSeek);
        k.Open(100);
        Assert.Equal(40, k.M.Position); Assert.Equal("seek 40", k.Last("seek")); Assert.True(k.M.Playing); Assert.Null(k.M.Toast);
        // paused meanwhile: it stays paused
        k = await new PlayerKit().Start(V("a")); k.Open(100).At(40);
        k.M.EngineFailed(k.Token, PlayerVerdict.NoSoundDevice, null); k.M.PlayPause(false); k.Open(100);
        Assert.False(k.M.Playing); Assert.Equal(40, k.M.Position);
    }

    [Fact]
    public async Task The_line_about_no_sound_keeps_what_was_already_said_about_the_file()
    {
        var k = new PlayerKit();
        k.Put(File(V("mute"), verdict: new(PlayState.Partial, "Its sound (X) can't be played here", null)));
        await k.Start(V("mute"));
        k.M.EngineFailed(k.Token, PlayerVerdict.NoSoundDevice, null); k.Open();
        Assert.Equal("Its sound (X) can't be played here. " + PlayerVerdict.RunsSilent, k.M.Notice);
    }

    [Fact]
    public async Task When_it_does_not_open_without_sound_either_the_card_says_so_and_opening_it_again_tries_again()
    {
        var k = await new PlayerKit().Start(V("a"));
        k.M.EngineFailed(k.Token, PlayerVerdict.NoSoundDevice, null);
        k.M.EngineFailed(k.Token, 4, null);
        Assert.Equal(1, k.Count("silent")); Assert.False(k.M.Loading); Assert.Null(k.M.Notice);
        Assert.Equal("No speakers or headphones are connected. Plug some in, or turn a sound device on in Windows' Sound settings, then open it again.", k.M.Cant!.Reason);
        k.Opened = new(new([V("a")]), null);
        await k.M.OpenAsync([V("a")], false); k.Open(100);
        Assert.Null(k.M.Cant); Assert.True(k.M.Playing);
    }

    [Fact]
    public async Task A_partial_file_plays_with_a_line_that_can_be_closed()
    {
        var k = new PlayerKit();
        k.Put(File(V("mute"), verdict: new(PlayState.Partial, "Its sound (X) can't be played here", null)));
        await k.Start(V("mute")); k.Open();
        Assert.True(k.M.Playing); Assert.Equal("Its sound (X) can't be played here", k.M.Notice);
        k.M.DismissNotice(); Assert.Null(k.M.Notice);
    }

    [Fact]
    public async Task What_is_on_is_named_from_its_tags_or_its_file()
    {
        var k = new PlayerKit();
        k.Put(File(A("t1"), tags: new() { Title = "Made Up", Artist = "Nobody", Album = "Nowhere", Year = "2001" }));
        await k.Start(A("t1"), A("plain"), V("film")); k.Open();
        Assert.Equal(new NowPlaying("Made Up", "Nobody · Nowhere", false, "Nobody", "Nowhere · 2001", null), k.M.NowShown);
        Assert.Equal("Made Up", k.M.WindowTitle);
        var s = k.M.Session!;
        Assert.Equal((SessionPlay.Playing, "Made Up", "Nobody", "Nowhere", 100.0), (s.Play, s.Title, s.Artist, s.Album, s.Duration));
        await k.M.PlayAtAsync(2, false); k.Open();
        Assert.Equal(("film", "Songs", true), (k.M.NowShown!.Title, k.M.NowShown.Sub, k.M.NowShown.Video));
        s = k.M.Session!;
        Assert.Equal((SessionPlay.Paused, "film", "Mantle Player", "Songs"), (s.Play, s.Title, s.Artist, s.Album));
    }

    [Fact]
    public async Task A_test_copy_tells_windows_media_controls_nothing()
    {
        var k = await new PlayerKit { Test = true }.Start(A("a")); k.Open();
        Assert.True(k.M.Playing); Assert.Null(k.M.Session);
    }

    // ---- resume ----

    [Fact]
    public async Task A_video_goes_on_where_it_was_left_and_can_start_over()
    {
        var k = new PlayerKit(); k.Put(File(V("a"), new ResumePlace(65, 100)));
        await k.Start(V("a")); k.Open(100);
        Assert.Contains("seek 65", k.Calls); Assert.Equal(65, k.M.Position);
        Assert.Equal(new PlayerToast("Resumed at 1:05", "Start over", false), k.M.Toast);
        k.M.ToastAction();
        Assert.Contains("seek 0", k.Calls); Assert.Contains("place a 0/100 now", k.Calls); Assert.Null(k.M.Toast);
    }

    [Fact]
    public async Task A_place_past_the_end_of_a_shorter_file_is_not_used()
    {
        var k = new PlayerKit(); k.Put(File(V("a"), new ResumePlace(65, 100)));
        await k.Start(V("a")); k.Open(40);
        Assert.Equal(0, k.Count("seek")); Assert.Null(k.M.Toast);
    }

    [Fact]
    public async Task The_place_is_kept_every_five_seconds_and_at_every_stop()
    {
        var k = await new PlayerKit().Start(V("a"), V("b")); k.Open(100);
        k.At(1); Assert.Equal(0, k.Count("place"));
        k.Wait(5.1).At(6); Assert.Contains("place a 6/100", k.Calls);
        k.At(7); Assert.Equal(1, k.Count("place"));
        k.M.PlayPause(); Assert.Contains("place a 7/100 now", k.Calls);
        k.M.PlayPause(); k.At(9);
        k.Slow[V("b")] = new(); k.Calls.Clear();
        k.M.Next();                                    // the queue names b already: the place is still a's
        Assert.Contains("place a 9/100 now", k.Calls); Assert.Equal(0, k.Count("place b"));
        k.Slow[V("b")].SetResult(new(File(V("b")), null)); k.Open(50).At(12); k.Calls.Clear();
        await k.M.CloseAsync();
        Assert.Contains("place b 12/50 now", k.Calls); Assert.Contains("queue 2@1", k.Calls); Assert.Contains("unload", k.Calls);
        k.M.PlayPause(); k.M.Load(new([V("c")])); Assert.Equal(2, k.M.Items.Count);
        Assert.Equal(0, k.Time.PendingTimers);
    }

    [Fact]
    public async Task An_item_that_ends_is_saved_as_ended_and_the_next_one_plays()
    {
        var k = await new PlayerKit().Start(A("a"), A("b")); k.Open(100).At(99);
        k.M.EngineEnded(k.Token);
        Assert.Contains("place a 100/100 now", k.Calls); k.Open(10); Assert.Equal(1, k.M.Index); Assert.True(k.M.Playing);
        k.M.EngineEnded(k.Token);
        Assert.Equal((1, false, true), (k.M.Index, k.M.Playing, k.M.Ended)); Assert.Null(k.M.Toast);
        k.M.PlayPause(); Assert.Equal("seek 0", k.Last("seek")); Assert.True(k.M.Playing);
    }

    // ---- controls ----

    [Fact]
    public async Task Play_pressed_while_a_file_opens_decides_whether_it_starts()
    {
        var k = await new PlayerKit().Start(V("a"));
        Assert.True(k.M.ShowsPause); Assert.Equal("Pause (Space)", k.M.PlayTitle);
        k.M.PlayPause(); Assert.False(k.M.ShowsPause); k.Open();
        Assert.False(k.M.Playing); Assert.Equal(0, k.Count("play"));
    }

    [Fact]
    public async Task Seeking_stays_inside_the_file()
    {
        var k = await new PlayerKit().Start(V("a")); k.M.SeekTo(5); Assert.Equal(0, k.Count("seek"));   // not open yet
        Assert.Equal("--:--", k.M.DurationText);
        k.Open(100).At(50);
        k.M.SeekBy(-90); Assert.Equal(0, k.M.Position); k.M.SeekBy(500); Assert.Equal(99.95, k.M.Position, 3);
        k.M.SeekDrag(0.25); Assert.Equal(("0:25", 0.25), (k.M.PositionText, k.M.Fraction));
        int n = k.Count("seek"); k.At(51); Assert.Equal("0:25", k.M.PositionText); Assert.Equal(n, k.Count("seek"));
        k.M.SeekDrop(); Assert.Equal("seek 25", k.Last("seek")); Assert.Equal("0:25 of 1:40", k.M.PositionName);
        k.M.SeekDrag(0.9); k.M.SeekCancel(); Assert.Equal(25, k.M.ShownPosition); Assert.Equal("1:15", k.M.PreviewText(0.75));
    }

    [Fact]
    public async Task Volume_steps_mutes_and_comes_back()
    {
        var k = await new PlayerKit { State = new(0.5) }.Start();
        Assert.Equal("high", k.M.VolumeIcon);
        k.M.VolumeBy(-0.05); Assert.Equal((0.45, "low", "45%"), (k.M.State.Volume, k.M.VolumeIcon, k.M.VolumeText));
        k.M.ToggleMute(); Assert.Equal(("mute", 0.0, "Unmute (M)", 0.45), (k.M.VolumeIcon, k.M.ShownVolume, k.M.MuteTitle, k.M.State.Volume));
        k.M.VolumeBy(-0.05); Assert.True(k.M.State.Muted);
        k.M.VolumeBy(0.05); Assert.Equal((0.45, false), (k.M.State.Volume, k.M.State.Muted));
        k.M.SetVolume(7); Assert.Equal(1, k.M.State.Volume); k.M.SetVolume(0); Assert.Equal("Unmute (M)", k.M.MuteTitle);
        k.M.ToggleMute(); Assert.Equal((0.5, false), (k.M.State.Volume, k.M.State.Muted));
        k.M.Wheel(3); Assert.Equal(0.55, k.M.State.Volume);
        Assert.Equal(0, k.Count("state")); k.Wait(0.5); Assert.Equal(1, k.Count("state")); Assert.Equal(0.55, k.State.Volume);
    }

    [Fact]
    public async Task Speed_steps_through_the_eight_and_is_kept_for_the_next_file()
    {
        var k = await new PlayerKit().Start(V("a"), V("b")); k.Open();
        k.M.StepSpeed(1); Assert.Equal(("1.25×", "Speed 1.25×"), (k.M.SpeedText, k.M.Toast!.Text));
        k.M.Next(); k.Open(); Assert.Equal("speed 1.25", k.Last("speed"));
        k.M.StepSpeed(-1); Assert.Equal("Speed normal", k.M.Toast!.Text);
        for (int i = 0; i < 9; i++) k.M.StepSpeed(1);
        Assert.Equal(2, k.M.State.Speed);
        k.M.ToggleMenu(PlayerMenuKind.Speed);
        Assert.Equal(["0.25×", "0.5×", "0.75×", "Normal", "1.25×", "1.5×", "1.75×", "2×"], k.M.Menu!.Items.Select(i => i.Label));
        Assert.Equal("2×", k.M.Menu.Items.Single(i => i.On).Label);
        k.M.Menu.Items[3].Pick(); Assert.Null(k.M.Menu); Assert.Equal(1, k.M.State.Speed);
        k.M.SetSpeed(3); Assert.Equal(1, k.M.State.Speed);
    }

    [Fact]
    public async Task Repeat_goes_off_all_this_one()
    {
        var k = await new PlayerKit().Start(A("a")); k.Open(10);
        Assert.False(k.M.CanNext); Assert.Equal("Repeat: off (R)", k.M.RepeatTitle);
        k.M.Next(); Assert.Equal("That was the last item in the play queue", k.M.Toast!.Text);
        k.M.StepRepeat(true); Assert.Equal(("Repeat: all (R)", "Repeat all", true), (k.M.RepeatTitle, k.M.Toast!.Text, k.M.CanNext));
        k.M.StepRepeat(true); Assert.Equal(("Repeat: this one (R)", "Repeat this one"), (k.M.RepeatTitle, k.M.Toast!.Text));
        int loads = k.Count("load"); k.M.EngineEnded(k.Token);
        Assert.Equal("seek 0", k.Last("seek")); Assert.True(k.M.Playing); Assert.Equal(loads, k.Count("load"));
        k.M.StepRepeat(true); Assert.Equal("Repeat off", k.M.Toast!.Text);
    }

    [Fact]
    public async Task Previous_restarts_after_three_seconds_and_repeat_all_wraps()
    {
        var k = await new PlayerKit().Start(A("a"), A("b"), A("c")); k.Open(10);
        k.M.Previous(); Assert.Equal((0, "seek 0"), (k.M.Index, k.Last("seek")));
        k.M.StepRepeat(); k.M.Previous(); Assert.Equal(2, k.M.Index); k.Open(10).At(4);
        k.M.Previous(); Assert.Equal((2, 0.0), (k.M.Index, k.M.Position));
        k.M.Next(); Assert.Equal(0, k.M.Index);
    }

    [Fact]
    public async Task Shuffle_plays_every_item_once_starting_from_the_current()
    {
        var k = await new PlayerKit().Start([.. Enumerable.Range(0, 20).Select(i => A("s" + i))]);
        await k.M.PlayAtAsync(7);
        k.M.ToggleShuffle(true); Assert.Equal(("Shuffle on", "Shuffle: on (S)"), (k.M.Toast!.Text, k.M.ShuffleTitle));
        var heard = new List<int> { k.M.Index };
        for (int i = 0; i < 19; i++) { k.M.Next(); heard.Add(k.M.Index); }
        Assert.Equal(20, heard.Distinct().Count()); Assert.NotEqual(Enumerable.Range(7, 13), heard.Take(13));
        k.M.Next(); Assert.Equal("That was the last item in the play queue", k.M.Toast!.Text);
        k.M.Previous(); Assert.Equal(heard[18], k.M.Index);
    }

    // ---- subtitles and sound tracks ----

    [Fact]
    public async Task Subtitles_show_line_by_line_and_a_bad_file_is_said()
    {
        var k = new PlayerKit();
        k.Put(File(V("a"), subs: [new("1", "en", "English"), new("2", null, "Bad"), new("3", "pt", "Portuguese")]));
        k.Subs["1"] = new([new(1, 2, "one"), new(1.5, 3, "two")], null); k.Subs["2"] = new([], "it is over 2 MB"); k.Subs["3"] = new([new(0, 9, "um")], null);
        await k.Start(V("a"));
        Assert.Equal("A subtitle file could not be used: it is over 2 MB", k.M.Toast!.Text);
        k.Open(10);
        Assert.Equal(["English", "Portuguese"], k.M.Subtitles); Assert.Equal((0, null, 1.0), (k.M.SubtitleChoice, k.M.SubtitleLine, k.M.SubtitleNext));
        k.At(1.6); Assert.Equal(("one\ntwo", 2.0), (k.M.SubtitleLine, k.M.SubtitleNext)); k.At(5); Assert.Null(k.M.SubtitleLine); Assert.Null(k.M.SubtitleNext);
        k.M.ToggleMenu(PlayerMenuKind.Subtitles); Assert.Equal(["Off", "English", "Portuguese"], k.M.Menu!.Items.Select(i => i.Label));
        k.M.Menu.Items[2].Pick(); Assert.Equal("um", k.M.SubtitleLine);
        k.M.ToggleSubtitles(); Assert.Equal(("Subtitles off", null, false), (k.M.Toast!.Text, k.M.SubtitleLine, k.M.State.Subtitles));
        k.M.ToggleSubtitles(); Assert.Equal("Subtitles: English", k.M.Toast!.Text);
    }

    [Fact]
    public async Task Subtitles_left_off_stay_off_and_built_in_ones_are_explained()
    {
        var k = new PlayerKit { State = new(Subtitles: false) };
        k.Put(File(V("a"), subs: [new("1", null, "Track 1")])); k.Subs["1"] = new([new(0, 9, "x")], null);
        k.Put(File(V("b"), tracks: [new(TrackType.Video, "h264", ""), new(TrackType.Text, "subrip", "")]));
        await k.Start(V("a"), V("b"), V("c")); k.Open();
        Assert.True(k.M.CanSubtitles); Assert.False(k.M.SubtitlesOn); Assert.Null(k.M.SubtitleLine);
        k.M.Next(); Assert.True(k.M.CanSubtitles);
        k.M.ToggleMenu(PlayerMenuKind.Subtitles); Assert.StartsWith("This file has 1 built-in subtitle track (", k.M.Menu!.Note); Assert.EndsWith("Mantle Player can't show yet", k.M.Menu.Note);
        k.M.Next(); Assert.Null(k.M.Menu); Assert.False(k.M.CanSubtitles); Assert.StartsWith("No subtitles for this file: put", k.M.SubtitlesTitle);
        k.M.ToggleSubtitles(); Assert.Equal("No subtitles for this file", k.M.Toast!.Text);
        k.M.ToggleMenu(PlayerMenuKind.Subtitles); Assert.Null(k.M.Menu);
    }

    [Fact]
    public async Task A_sound_track_can_be_picked_when_there_is_more_than_one()
    {
        var k = await new PlayerKit().Start(V("a"), V("b")); k.Open(9, new SoundTrack("Main", "en"), new SoundTrack(" ", "pt"), new SoundTrack(null, null));
        Assert.Equal("Sound track (3)", k.M.SoundTitle);
        k.M.ToggleMenu(PlayerMenuKind.Sound); Assert.Equal(["Main", "PT", "Track 3"], k.M.Menu!.Items.Select(i => i.Label));
        k.M.Menu.Items[1].Pick(); Assert.Contains("sound 1", k.Calls); Assert.Equal(1, k.M.Sound);
        k.M.Next(); k.Open(9, new SoundTrack(null, null));
        Assert.False(k.M.CanSound); Assert.Equal("This file has one sound track", k.M.SoundTitle); k.M.ToggleMenu(PlayerMenuKind.Sound); Assert.Null(k.M.Menu);
    }

    // ---- the window ----

    [Fact]
    public async Task Full_screen_is_for_video_and_its_controls_hide_while_it_plays()
    {
        var k = await new PlayerKit().Start(A("song"), V("film")); k.Open();
        k.M.SetFull(true); Assert.False(k.M.Full); Assert.Equal(0, k.Count("full"));
        k.M.Next(); k.Open(); k.M.Go(PlayerView.Queue);
        k.M.VideoDoubleClick(); Assert.True(k.M.Full); Assert.Equal(PlayerView.Now, k.M.View); Assert.Equal("Exit full screen (F or Esc)", k.M.FullTitle);
        k.Wait(2.6); Assert.True(k.M.ControlsHidden); k.M.Stirred(); Assert.False(k.M.ControlsHidden);
        k.M.ToggleMenu(PlayerMenuKind.Speed); k.Wait(5); Assert.False(k.M.ControlsHidden);
        Assert.True(k.M.Key(0x1B)); Assert.True(k.M.Full); Assert.Null(k.M.Menu); k.Wait(3); Assert.True(k.M.ControlsHidden);
        k.M.VideoClick(); Assert.False(k.M.ControlsHidden); k.Wait(5); Assert.False(k.M.ControlsHidden);
        k.M.SetMini(true); Assert.Equal((false, true, "mini True video"), (k.M.Full, k.M.Mini, k.Last("mini")));
        Assert.True(k.M.Key(0x1B)); Assert.False(k.M.Mini); Assert.False(k.M.Key(0x1B));
    }

    [Fact]
    public async Task A_window_that_does_not_change_is_said_and_the_state_stays_true()
    {
        var k = await new PlayerKit { WindowFails = "Windows refused" }.Start(V("a")); k.Open();
        k.M.SetFull(true); Assert.False(k.M.Full); Assert.Equal("The window did not change: Windows refused", k.M.Toast!.Text);
        k.M.SetMini(true); Assert.False(k.M.Mini);
        Assert.Equal("Mantle Player has no window action \"abcdefghijklmnopqrst\"", k.M.WindowOp("abcdefghijklmnopqrstuvwxyz"));
        k.WindowFails = null; Assert.Null(k.M.WindowOp("mini")); Assert.Null(k.M.WindowOp("full")); Assert.True(k.M.Full && !k.M.Mini); Assert.Null(k.M.WindowOp("unfull"));
    }

    [Fact]
    public void The_window_opens_centred_goes_back_where_it_was_and_the_mini_one_sits_in_the_corner()
    {
        var work = new PlayerRect(0, 48, 1920, 1032);
        Assert.Equal(new(470, 244, 980, 640), PlayerWindowRules.Place(null, work));
        Assert.Equal(new(10, 60, 700, 500), PlayerWindowRules.Place(new(10, 60, 700, 500), work));
        Assert.Equal(new(470, 244, 980, 640), PlayerWindowRules.Place(new(4000, 60, 700, 500), work));   // its display is gone
        Assert.Equal(new(0, 0, 800, 500), PlayerWindowRules.Place(null, new(0, 0, 800, 500)));
        Assert.Equal(new(1504, 804, 400, 260), PlayerWindowRules.Mini(true, work)); Assert.Equal(new(1524, 952, 380, 112), PlayerWindowRules.Mini(false, work));
    }

    // ---- keys ----

    [Fact]
    public async Task Every_key_does_its_one_thing()
    {
        var k = await new PlayerKit { State = new(0.5) }.Start(V("a"), V("b"), V("c")); k.Open(100).At(50);
        bool Key(int vk, bool shift = false) => k.M.Key(vk, shift: shift);
        Assert.True(Key(0x20)); Assert.False(k.M.Playing); Assert.True(Key('K')); Assert.True(k.M.Playing);
        Key(0x27); Assert.Equal(55, k.M.Position); Key(0x25); Assert.Equal(50, k.M.Position); Key('J'); Assert.Equal(40, k.M.Position); Key('L'); Assert.Equal(50, k.M.Position);
        Key(0x26); Assert.Equal(0.55, k.M.State.Volume); Key(0x28); Assert.Equal(0.5, k.M.State.Volume);
        Key('M'); Assert.True(k.M.State.Muted); Key('M'); Assert.False(k.M.State.Muted);
        Key('3'); Assert.Equal(30, k.M.Position); Key(0x67); Assert.Equal(70, k.M.Position); Key(0x24); Assert.Equal(0, k.M.Position); Key(0x23); Assert.Equal(99.9, k.M.Position, 3);
        Key(0xBE, true); Assert.Equal(1.25, k.M.State.Speed); Key(0xBC, true); Assert.Equal(1, k.M.State.Speed);
        Key('S'); Assert.True(k.M.State.Shuffle); Key('S'); Key('R'); Assert.Equal(RepeatMode.All, k.M.State.Repeat);
        Key('C'); Assert.Equal("No subtitles for this file", k.M.Toast!.Text);
        Key('F'); Assert.True(k.M.Full); Key('F'); Assert.False(k.M.Full);
        Key('N', true); Assert.Equal(1, k.M.Index); k.Open(); Key('P', true); Assert.Equal(0, k.M.Index);
        Assert.False(Key('N')); Assert.False(Key('Q')); Assert.False(Key(0xBE));
        Assert.True(k.M.Key('O', ctrl: true)); Assert.True(k.M.Key('F', ctrl: true)); Assert.True(k.M.Key('M', ctrl: true)); Assert.True(k.M.Mini);
        Assert.Contains("pick files", k.Calls); Assert.Contains("focus search", k.Calls);
    }

    [Fact]
    public async Task Keys_that_belong_to_something_else_are_left_alone()
    {
        var k = await new PlayerKit().Start(V("a")); k.Open(100).At(50);
        Assert.False(k.M.Key('K', place: KeyPlace.Typing)); Assert.False(k.M.Key('3', place: KeyPlace.InMenu)); Assert.False(k.M.Key('K', alt: true)); Assert.False(k.M.Key('K', win: true));
        Assert.False(k.M.Key(0x20, place: KeyPlace.OnButton)); Assert.False(k.M.Key(0x24, place: KeyPlace.OnButton)); Assert.False(k.M.Key(0x26, place: KeyPlace.InList)); Assert.False(k.M.Key('S', ctrl: true));
        Assert.False(k.M.Key(0xB3));   // Media keys come through Windows' own controls
        Assert.True(k.M.Playing); Assert.Equal((50, 1.0), (k.M.Position, k.M.State.Volume));
        Assert.True(k.M.Key('O', ctrl: true, place: KeyPlace.Typing)); Assert.False(k.M.Key(0x1B, place: KeyPlace.Typing));
        k.M.AskSave(); Assert.False(k.M.Key('K')); Assert.True(k.M.Playing); Assert.True(k.M.Key(0x1B)); Assert.False(k.M.SaveDialog);
    }

    [Fact]
    public void A_button_owns_Space_only_when_the_keyboard_was_brought_to_it()
    {
        object speed = new(), mute = new(); var o = new PlayerKeyOwner();
        o.KeyDown(speed); Assert.True(o.Owns(speed));                                                   // Tab to it, then Space
        Assert.False(o.GiveBack(speed, openedByMouse: false)); o.KeyDown(speed); Assert.True(o.Owns(speed));   // its menu was opened and closed with keys
        o.MouseDown(null); Assert.True(o.GiveBack(speed, true)); o.KeyDown(speed); Assert.False(o.Owns(speed)); Assert.True(o.Owns(mute));   // a row clicked
        o.KeyDown(speed); Assert.False(o.Owns(speed));                                                  // and it stays so for the next key
        o.KeyDown(mute); o.KeyDown(speed); Assert.True(o.Owns(speed));                                  // until Tab goes away and comes back
        Assert.True(o.GiveBack(speed, openedByMouse: true)); o.KeyDown(speed); Assert.False(o.Owns(speed));    // opened with the mouse, closed with Esc
        o.KeyDown(mute); o.MouseDown(mute); o.KeyDown(mute); Assert.False(o.Owns(mute));                // Tab to it, then a click somewhere
        o.MouseDown(null); Assert.True(o.GiveBack(speed, openedByMouse: false));                        // opened with a key, closed with a click
    }

    // ---- the queue ----

    [Fact]
    public async Task Removing_an_item_can_be_undone_and_the_playing_one_gives_way_to_the_next()
    {
        var k = await new PlayerKit().Start(A("a"), A("b"), A("c")); k.Open(); await k.M.PlayAtAsync(1); k.Open(100).At(20);
        k.M.RemoveAt(0); Assert.Equal((0, "Removed a", "Undo"), (k.M.Index, k.M.Toast!.Text, k.M.Toast.Action)); Assert.True(k.M.IsCurrent(A("B")));
        k.M.ToastAction(); Assert.Equal((1, 3), (k.M.Index, k.M.Items.Count)); Assert.True(k.M.IsCurrent(A("b")));
        k.Calls.Clear(); k.M.RemoveAt(1); Assert.Contains("place b 20/100 now", k.Calls); k.Open(); Assert.True(k.M.IsCurrent(A("c")) && k.M.Playing);
        k.M.PlayPause(); k.M.RemoveAt(1); k.Open(); Assert.True(k.M.IsCurrent(A("a"))); Assert.False(k.M.Playing);   // it was paused: it stays quiet
        k.M.RemoveAt(0); Assert.True(k.M.ShowsNothing); Assert.Equal(-1, k.M.Index); Assert.Null(k.M.Session); Assert.False(k.M.CanPrevious);
        k.M.ToastAction(); Assert.Equal([A("a")], k.M.Items);
        k.M.PlayPause(); k.Open(); Assert.True(k.M.Playing);
    }

    [Fact]
    public async Task Clearing_the_queue_can_be_undone_and_comes_back_paused()
    {
        var k = await new PlayerKit().Start(A("a"), A("b")); k.Open(); k.M.Next(); k.Open();
        k.M.ClearQueue(); Assert.Empty(k.M.Items); Assert.True(k.M.ShowsNothing);
        k.M.ToastAction(); k.Open(); Assert.Equal((1, 2, false), (k.M.Index, k.M.Items.Count, k.M.Playing));
        k.Wait(1); Assert.Equal("queue 2@1", k.Last("queue"));
    }

    [Fact]
    public async Task A_save_that_fails_is_said_once()
    {
        var k = await new PlayerKit { SaveFails = "the queue could not be saved" }.Start(A("a"), A("b")); k.Wait(0.5);
        Assert.Equal("The queue could not be saved", k.M.Toast!.Text); k.M.DismissToast();
        k.M.Next(); k.Wait(0.5); Assert.Null(k.M.Toast);
    }

    [Fact]
    public async Task A_toast_leaves_by_itself_later_when_it_has_an_action()
    {
        var k = await new PlayerKit().Start(A("a"), A("b"));
        k.M.ToggleShuffle(true); k.Wait(4.4); Assert.NotNull(k.M.Toast); k.Wait(0.2); Assert.Null(k.M.Toast);
        k.M.RemoveAt(1); k.Wait(6.9); Assert.NotNull(k.M.Toast); k.Wait(0.2); Assert.Null(k.M.Toast);
        k.M.ToastAction(); Assert.Single(k.M.Items);
    }

    // ---- playlists ----

    [Fact]
    public async Task The_queue_is_saved_as_a_playlist_played_deleted_and_brought_back()
    {
        var k = await new PlayerKit().Start(); k.M.AskSave(); Assert.False(k.M.SaveDialog);
        k.M.Load(new([A("a"), V("b")])); k.M.AskSave(); Assert.True(k.M.SaveDialog);
        Assert.False(await k.M.SaveQueueAsAsync("  ")); Assert.True(k.M.SaveDialog);
        Assert.True(await k.M.SaveQueueAsAsync(" Mix ")); Assert.False(k.M.SaveDialog); Assert.Equal("Saved “Mix” (2)", k.M.Toast!.Text);
        k.M.Go(PlayerView.Playlists); k.M.OpenPlaylist(k.M.Playlists[0].Id); Assert.Equal("Mix", k.M.PlaylistsHead);
        k.M.PlayPlaylist(1); Assert.Equal((1, PlayerView.Now), (k.M.Index, k.M.View));
        await k.M.DeletePlaylistAsync(); Assert.Empty(k.M.Playlists); Assert.Equal(("Deleted “Mix”", "Undo", "Playlists"), (k.M.Toast!.Text, k.M.Toast.Action, k.M.PlaylistsHead));
        k.M.ToastAction(); Assert.Equal("Mix", k.M.Playlists.Single().Name);
        k.M.OpenPlaylist("nope"); Assert.Equal("That playlist is gone", k.M.Toast!.Text);
        k.SaveFails = "disk full"; await k.M.SaveQueueAsAsync("Two"); Assert.Equal("Disk full", k.M.Toast!.Text);
    }

    // ---- the library ----

    static LibraryView View(int songs, int videos) => LibraryView.Empty with {
        Songs = Enumerable.Range(0, songs).Select(i => new Song(A("s" + i), "S" + i, null, null, null, null, null, null, null, null, 0, 1)).ToArray(),
        Videos = Enumerable.Range(0, videos).Select(i => new VideoItem(V("v" + i), "V" + i, "Films", 0, 1)).ToArray(),
    };

    [Fact]
    public async Task The_library_says_what_it_is_doing_and_why_it_is_empty()
    {
        var k = new PlayerKit { Lib = new(LibraryView.Empty, true, ["Music", "Videos"]) }; Assert.Null(k.M.MusicEmpty);
        await k.Start();
        Assert.Equal(("Reading your Music and Videos folders…", "Reading your music…", "Reading your videos…"), (k.M.LibraryNote, k.M.MusicEmpty!.Title, k.M.VideosEmpty!.Title));
        k.Lib = k.Lib with { Scanning = false }; k.M.LibraryChanged();
        Assert.Equal(("", "No music yet", true), (k.M.LibraryNote, k.M.MusicEmpty!.Title, k.M.MusicEmpty.CanOpenFiles)); Assert.False(k.M.CanPlayAll);
        k.Lib = new(View(3, 2) with { Reason = "one folder could not be read" }, false, ["Music"]); k.M.LibraryChanged();
        Assert.Equal("one folder could not be read", k.M.LibraryNote); Assert.Null(k.M.MusicEmpty); Assert.Null(k.M.VideosEmpty);
        await k.M.RescanAsync(); Assert.True(k.M.Scanning); Assert.Equal("Reading your Music folder…", k.M.LibraryNote);
        await k.M.RescanAsync(); Assert.Equal(1, k.Count("rescan"));
    }

    [Fact]
    public async Task Playing_from_the_library_queues_the_whole_list_shown()
    {
        var k = await new PlayerKit { Lib = new(View(5, 2), false, ["Music"]) }.Start();
        k.M.PlaySong(3); Assert.Equal((5, 3, PlayerView.Now), (k.M.Items.Count, k.M.Index, k.M.View));
        k.M.PlayVideo(1); Assert.Equal((2, 1), (k.M.Items.Count, k.M.Index));
        k.M.PlayAll(true); Assert.True(k.M.State.Shuffle); Assert.Equal(5, k.M.Items.Count);
        k.M.PlayAll(false); Assert.Equal((false, 0), (k.M.State.Shuffle, k.M.Index));
    }

    [Fact]
    public async Task Search_waits_for_the_typing_to_stop_and_goes_where_the_matches_are()
    {
        var k = new PlayerKit { LibFor = q => new(q == "vid" ? View(0, 2) : q == "none" ? View(0, 0) : View(2, 2), false, []) };
        await k.Start(A("a")); Assert.Equal(PlayerView.Now, k.M.View); int asks = k.Count("library");
        k.M.Search("v"); k.Wait(0.1); k.M.Search(" vid "); k.Wait(0.2);
        Assert.Equal((asks + 1, "vid", PlayerView.Videos), (k.Count("library"), k.M.Query, k.M.View));
        k.M.Search("none"); k.Wait(0.2);
        Assert.Equal((PlayerView.Videos, "No videos match “none”", "No music matches “none”", "Try fewer words"), (k.M.View, k.M.VideosEmpty!.Title, k.M.MusicEmpty!.Title, k.M.MusicEmpty.Text)); Assert.False(k.M.MusicEmpty.CanOpenFiles);
        k.M.Go(PlayerView.Queue); k.M.Search("so"); k.Wait(0.2); Assert.Equal(PlayerView.Songs, k.M.View);
        k.M.Go(PlayerView.Queue); k.M.Search(""); k.Wait(0.2); Assert.Equal(PlayerView.Queue, k.M.View);
    }

    [Fact]
    public async Task Pictures_are_asked_for_once_24_at_a_time_and_a_failure_is_said_in_the_view()
    {
        var k = await new PlayerKit().Start(); k.Seen = 0;
        for (int i = 0; i < 30; i++) { Assert.Null(k.M.Thumb(V("v" + i))); k.M.Thumb(V("v" + i)); }
        k.Wait(1); Assert.Equal(["thumbs 24", "thumbs 6"], k.Calls.Where(c => c.StartsWith("thumbs", StringComparison.Ordinal)));
        Assert.Equal(V("v1") + ".png", k.M.Thumb(V("v1"))); Assert.Null(k.M.Thumb(V("v0"))); k.Wait(1); Assert.Equal(2, k.Count("thumbs"));
        Assert.Equal("Windows did not make the thumbnails (1 of them)", k.M.LibraryNote); Assert.True(k.Seen.HasFlag(PlayerPart.Thumbs));
    }

    [Fact]
    public async Task The_big_play_is_only_over_a_paused_film()
    {
        var k = await new PlayerKit().Start(V("film")); Assert.False(k.M.ShowsBigPlay);         // asked for, not open yet
        k.Open(); Assert.False(k.M.ShowsBigPlay);                                               // it plays
        k.M.PlayPause(); Assert.True(k.M.ShowsBigPlay);
        k.M.PlayPause(); Assert.False(k.M.ShowsBigPlay);

        var song = (await new PlayerKit().Start(A("song"))).Open(); song.M.PlayPause();
        Assert.False(song.M.Playing); Assert.False(song.M.ShowsBigPlay);

        var none = await new PlayerKit().Start(); Assert.True(none.M.ShowsNothing); Assert.False(none.M.ShowsBigPlay);

        var bad = new PlayerKit(); bad.Put(PlayerKit.File(V("bad"), verdict: new(PlayState.No, "why", null)));
        await bad.Start(V("bad")); Assert.NotNull(bad.M.Cant); Assert.False(bad.M.Playing); Assert.False(bad.M.ShowsBigPlay);
        var broke = (await new PlayerKit().Start(V("film"))).Open(); broke.M.PlayPause(); Assert.True(broke.M.ShowsBigPlay);
        broke.M.EngineFailed(broke.Token, 3, null); Assert.NotNull(broke.M.Cant); Assert.False(broke.M.ShowsBigPlay);
    }

    [Fact]
    public async Task Play_all_and_shuffle_are_on_only_with_songs()
    {
        var k = new PlayerKit { Lib = new(View(0, 2), false, ["Music", "Videos"]) }; Assert.False(k.M.CanPlayAll);
        await k.Start(); Assert.False(k.M.CanPlayAll);                                          // films are not songs
        k.Lib = new(View(3, 2), false, ["Music", "Videos"]); k.M.LibraryChanged(); Assert.True(k.M.CanPlayAll);
        k.Lib = new(View(0, 0), false, ["Music", "Videos"]); k.M.LibraryChanged(); Assert.False(k.M.CanPlayAll);
    }

    [Fact]
    public async Task Paused_it_leaves_no_timer_behind()
    {
        var k = (await new PlayerKit { Lib = new(View(3, 2), false, ["Music"]) }.Start(V("film"), A("song"))).Open();
        k.M.SetFull(true); k.M.Search("so"); k.M.Thumb(V("film")); k.M.SetVolume(40); k.M.RemoveAt(1);
        Assert.True(k.Time.PendingTimers > 0);
        k.M.PlayPause(); Assert.False(k.M.Playing);
        k.Wait(30);
        Assert.Equal(0, k.Time.PendingTimers);
    }

    /// The window half of "idle is free" and of "no movement with animations off": how the window's own code may move things and may
    /// wait. Every movement is one of LevitateMotion's, which is a quick fade with Windows' animations off (LevitateTests).
    [Fact]
    public void The_window_has_no_frame_loop_and_moves_only_through_the_shared_motion()
    {
        var files = System.IO.Directory.GetFiles(System.IO.Path.Combine(NativeDir(), "src", "Mantle.App", "Surfaces", "Player"), "*.cs");
        Assert.True(files.Length >= 10, "the player's window moved: this test reads nothing");
        var timers = new List<string>();
        foreach (var path in files)
        {
            string name = System.IO.Path.GetFileName(path); var lines = System.IO.File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                string l = lines[i], at = $"{name}:{i + 1}: {l.Trim()}";
                foreach (var loop in new[] { "CompositionTarget", "DispatcherTimer", "Storyboard", "StartAnimation", "PeriodicTimer", "System.Threading.Timer", "BackdropFilter" }) Assert.False(l.Contains(loop, StringComparison.Ordinal), at);
                if (l.Contains("Transition {", StringComparison.Ordinal)) Assert.True(l.Contains("LevitateMotion.Reduced() ? null :", StringComparison.Ordinal), "it moves with animations off: " + at);
                if (l.Contains("CreateTimer(", StringComparison.Ordinal)) { timers.Add(name); if (name == "PlayerWindow.cs") Assert.Contains("IsRepeating = false", lines[i + 1], StringComparison.Ordinal); }
            }
        }
        // the engine's is the clock of a song without a sound device, which stops with the song; the window's are the shared one-shot ones
        Assert.Equal(["PlayerEngine.cs"], timers);
        string shared = System.IO.File.ReadAllText(System.IO.Path.Combine(NativeDir(), "src", "Mantle.App", "Shell", "Windows", "WindowTimers.cs"));
        Assert.Equal(2, shared.Split("CreateTimer(").Length);
        Assert.Contains("IsRepeating = false", shared, StringComparison.Ordinal);
        Assert.DoesNotContain("IsRepeating = true", shared, StringComparison.Ordinal);
    }
    static string NativeDir([System.Runtime.CompilerServices.CallerFilePath] string here = "") => System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(here)!, "..", "..", "..", ".."));

    [Fact]
    public async Task The_view_is_kept_for_the_next_start_but_not_now_playing()
    {
        var k = await new PlayerKit().Start(); k.M.Go(PlayerView.Playlists); k.M.Go(PlayerView.Now); k.Wait(0.5);
        Assert.Equal("playlists", k.State.View);
        Assert.Equal(("É", "?", "1 song", "2 songs", "1 item"), (PlayerModel.Initial("érica"), PlayerModel.Initial(null), PlayerModel.SongsWord(1), PlayerModel.SongsWord(2), PlayerModel.ItemsWord(1)));
        Assert.Equal(("Unknown album", "Unknown artist", "Video", "Music"), (PlayerModel.AlbumName(null), PlayerModel.ArtistName(null), PlayerModel.KindWord(V("a")), PlayerModel.KindWord(A("a"))));
    }
}

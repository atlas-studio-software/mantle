using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Features.ScreenRec;
using Xunit;

namespace Mantle.Core.Tests.Features.ScreenRec;

// lane rec-1221: the rules and words of recording, with nothing running
public sealed class ScreenRecCoreTests
{
    static JsonElement J(string s) { using JsonDocument d = JsonDocument.Parse(s); return d.RootElement.Clone(); }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(5.9, "0:05")]
    [InlineData(65, "1:05")]
    [InlineData(3725, "1:02:05")]
    [InlineData(-3, "0:00")]
    [InlineData(double.NaN, "0:00")]
    public void Clock_reads_like_a_video(double secs, string want) => Assert.Equal(want, ScreenRecCore.Clock(secs));

    [Theory]
    [InlineData(10, "1 KB")]
    [InlineData(2048, "2 KB")]
    [InlineData(1572864, "1.5 MB")]
    [InlineData(3221225472, "3.0 GB")]
    public void Size_in_words(long n, string want) => Assert.Equal(want, ScreenRecCore.Size(n));

    [Fact]
    public void The_file_is_named_by_the_local_time()
        => Assert.Equal("Recording 2026-03-04 050607.mp4", ScreenRecCore.RecordingName(new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(-5))));

    [Fact]
    public void A_pick_becomes_a_target_or_says_why_not()
    {
        Assert.Equal(RecTarget.Window("42"), ScreenRecCore.TargetFrom("window", null, "42", null, null, null, null).Target);
        Assert.Equal("no window was picked to record", ScreenRecCore.TargetFrom("window", null, "0", null, null, null, null).Why);
        RecTarget t = ScreenRecCore.TargetFrom("region", null, null, -100, 20, 300, 200).Target!;
        Assert.Equal(("monitor", 50, 120, new RecRect(-100, 20, 300, 200)), (t.Mode, t.X, t.Y, t.Crop!.Value));
        Assert.Equal("the area is too small to record (63 × 200; pick at least 64 × 64)", ScreenRecCore.TargetFrom("region", null, null, 0, 0, 63, 200).Why);
        Assert.Equal("the area is too big to record (5000 × 200; at most 4096 on a side)", ScreenRecCore.TargetFrom("region", null, null, 0, 0, 5000, 200).Why);
        Assert.Equal("no area was picked to record", ScreenRecCore.TargetFrom("region", null, null, 0, 0, null, 200).Why);
        Assert.Equal("no window was picked to record", ScreenRecCore.TargetFrom("window", null, null, null, null, null, null).Why);
        Assert.Equal("say what to record: an area, a window or a screen", ScreenRecCore.TargetFrom("tab", null, null, 0, 0, 100, 200).Why);
        Assert.Equal("say what to record: an area, a window or a screen", ScreenRecCore.TargetFrom(null, null, null, null, null, null, null).Why);
    }

    [Fact]
    public void Games_are_never_recorded()
    {
        RecTarget win = RecTarget.Window("42");
        Assert.Null(ScreenRecCore.Refusal(win, null, null, "notepad.exe", false, 0, 7));
        string? why = ScreenRecCore.Refusal(win, null, null, @"C:\Games\VALORANT.exe", false, 0, 7);
        Assert.Contains("a game, and Mantle never records games. " + ScreenRecCore.GameBar, why);
        Assert.Equal(ScreenRecCore.TestOnly, ScreenRecCore.Refusal(win, null, null, "notepad.exe", true, 9, 7));
        Assert.Null(ScreenRecCore.Refusal(win, null, null, "notepad.exe", true, 7, 7));
    }

    [Fact]
    public void The_spec_is_the_recorders_first_line()
    {
        JsonObject o = ScreenRecCore.SpecFor(RecTarget.Area(new(10, 20, 300, 200)), 60, true, false, @"D:\x\a.mp4");
        Assert.Equal("{\"mode\":\"monitor\",\"x\":160,\"y\":120,\"crop\":{\"x\":10,\"y\":20,\"w\":300,\"h\":200},\"fps\":60,\"audio\":true,\"mic\":false,\"out\":\"D:\\\\x\\\\a.mp4\",\"maxSecs\":14400,\"minFreeMb\":1024,\"test\":false,\"allowPid\":0,\"testSecs\":0}", o.ToJsonString());
        Assert.Equal(30, (int)ScreenRecCore.SpecFor(RecTarget.Window("5"), 45, false, true, "a")["fps"]!);
    }

    [Fact]
    public void Events_fold_into_the_status_and_the_card()
    {
        var s = new RecStatus("starting");
        s = ScreenRecCore.Reduce(s, J("{\"ev\":\"ready\",\"w\":640,\"h\":480,\"fps\":30,\"encoder\":{\"name\":\"H264 X\",\"hardware\":true},\"audio\":{\"system\":\"on\",\"mic\":\"off\"},\"border\":\"off\"}"));
        Assert.Equal(("starting", 640, 480, "H264 X", true, "on"), (s.Phase, s.W, s.H, s.Encoder, s.Hardware, s.System));
        s = ScreenRecCore.Reduce(s, J("{\"ev\":\"started\",\"ms\":200}"));
        s = ScreenRecCore.Reduce(s, J("{\"ev\":\"tick\",\"secs\":3,\"frames\":90,\"late\":2,\"bytes\":1000}"));
        Assert.Equal(("recording", 3d, 90L, 2L), (s.Phase, s.Secs, s.Frames, s.Late));
        s = ScreenRecCore.Reduce(s, J("{\"ev\":\"unheard of\"}"));
        RecStatus d = ScreenRecCore.Reduce(s, J("{\"ev\":\"done\",\"why\":\"the window closed\",\"path\":\"D:\\\\x\\\\a.mp4\",\"secs\":65,\"bytes\":1572864,\"frames\":1950}"));
        Assert.Equal(new RecCard("Recording saved", "1:05 · 640 × 480 · 1.5 MB", false, "Stopped because the window closed", "a.mp4"), ScreenRecCore.Card(d));
        Assert.Null(ScreenRecCore.Reduce(s, J("{\"ev\":\"done\",\"why\":\"stop\",\"path\":\"a.mp4\"}"), "stop").Note);
        Assert.Equal("Stopped because a game started", ScreenRecCore.Reduce(s, J("{\"ev\":\"done\",\"why\":\"stop\",\"path\":\"a.mp4\"}"), "a game started").Note);
        Assert.Equal("Stopped because Mantle closed", ScreenRecCore.StopWords("Mantle closed"));
        Assert.Equal("Stopped early: the graphics card was reset", ScreenRecCore.StopWords("error: the graphics card was reset"));
        RecStatus f = ScreenRecCore.Reduce(s, J("{\"ev\":\"error\",\"error\":\"the disk is full\"}"));
        Assert.Equal(new RecCard("Recording not saved", "the disk is full", true), ScreenRecCore.Card(f));
    }

    [Fact]
    public void Sound_that_is_not_in_the_video_is_said_on_the_card()
    {
        static RecStatus Ready(string system, string mic) => ScreenRecCore.Reduce(new RecStatus("starting"),
            J("{\"ev\":\"ready\",\"w\":640,\"h\":480,\"audio\":{\"system\":\"" + system + "\",\"mic\":\"" + mic + "\"}}"));
        static string? Note(RecStatus s, string audio, string why = "stop") => ScreenRecCore.Card(ScreenRecCore.Reduce(s,
            J("{\"ev\":\"done\",\"why\":\"" + why + "\",\"path\":\"a.mp4\",\"secs\":2,\"audio\":[" + audio + "]}"), why == "stop" ? "stop" : null)).Note;
        const string Fine = "{\"name\":\"system sound\",\"why\":null}", None = "{\"name\":\"system sound\",\"why\":\"there is no sound output device\"}";
        Assert.Null(Note(Ready("on", "off"), Fine));
        Assert.Null(Note(Ready("off", "off"), ""));                  // switched off is not a fault
        Assert.Equal("No PC sound in the video: there is no sound output device", Note(Ready("there is no sound output device", "off"), None));
        Assert.Equal("The PC sound stopped early: the device went away mid-recording",
            Note(Ready("on", "off"), "{\"name\":\"system sound\",\"why\":\"the device went away mid-recording\"}"));
        Assert.Equal("Stopped because the window closed\nNo microphone sound in the video: there is no microphone",
            Note(Ready("on", "there is no microphone"), Fine + ",{\"name\":\"microphone\",\"why\":\"there is no microphone\"}", "the window closed"));
    }

    [Fact]
    public void A_test_records_only_its_stand_in()
    {
        Assert.Equal(new RecStandIn("55", 66, 640, 400), ScreenRecCore.ParseStandIn("55:66:640:400"));
        Assert.Null(ScreenRecCore.ParseStandIn("0:66"));
        Assert.Null(ScreenRecCore.ParseStandIn(null));
        var si = new RecStandIn("55", 66, 640, 400);
        Assert.Equal(RecTarget.Window("55"), ScreenRecCore.TestTarget(RecTarget.Window("1"), "window", si));
        Assert.Equal(new RecTarget("window", "55", 0, 0, new RecRect(160, 100, 320, 200)), ScreenRecCore.TestTarget(RecTarget.Area(new(0, 0, 320, 200)), "region", si));
    }
}

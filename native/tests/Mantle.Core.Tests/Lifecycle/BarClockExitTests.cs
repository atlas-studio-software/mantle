using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// Lane quit-stowed (EM t_65616e). Run 46781817900, QuitExitTests at 30 cycles per test: 11 of 60 quits died 0xC000027B, and
/// ExitTrace named the same error every time, after "exit: asked the app loop to end": COMException 0x8000FFFF in
/// ITextBlockMethods.get_Text from Mantle.App.BarWindow.Tick, called by the bar clock's DispatcherQueueTimer. The dumps'
/// stack: CoreMessagingXP DispatcherQueueTimer::TimerCallback under DispatcherQueueController::ShutdownQueue (WinUI drains
/// the queue after Application.Exit, timers included). Read as source (no WinUI in this project): the clock's tick does
/// nothing once the exit has begun, and the bar stops its clock when it closes.
public class BarClockExitTests
{
    static string NativeDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));
    static string Bar => Regex.Replace(File.ReadAllText(Path.Combine(NativeDir(), "src", "Mantle.App", "BarWindow.xaml.cs")), @"//[^\r\n]*", "");

    [Fact]
    public void The_bar_clock_never_paints_after_the_exit_began()
    {
        var tick = Regex.Match(Bar, @"_clock\.Tick \+= \(_, _\) => \{(?<body>[^\r\n]*)\};");
        Assert.True(tick.Success, "no _clock.Tick handler in BarWindow.xaml.cs");
        string body = tick.Groups["body"].Value;
        int gate = body.IndexOf("if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;", StringComparison.Ordinal);
        Assert.True(gate >= 0, "the bar clock's tick does not check the exit gate: " + body);
        Assert.True(gate < body.IndexOf("Tick();", StringComparison.Ordinal), "the bar clock paints before it checks the exit gate: " + body);
    }

    [Fact]
    public void A_closed_bar_stops_its_clock()
    {
        var closed = Regex.Match(Bar, @"\n\s*Closed \+= \(_, _\) => \{(?<body>[^\r\n]*)\};");
        Assert.True(closed.Success, "no block Closed handler in BarWindow's constructor");
        Assert.Contains("_clock.Stop();", closed.Groups["body"].Value);
    }
}

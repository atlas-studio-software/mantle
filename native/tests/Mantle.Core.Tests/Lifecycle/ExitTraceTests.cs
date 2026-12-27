using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Mantle.Core.Lifecycle;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// ExitTrace (lane quit-stowed, EM t_65616e): from the moment the exit begins, every error thrown in the process is written
/// to the app log file with its type, HRESULT, message and the stack that threw it; never a path or a file name.
/// CI run 46723713771: QuitExitTests cycle 2 died 0xC000027B after "exit: asked the app loop to end" and said nothing.
[Collection("LastChance file")]
public class ExitTraceTests
{
    const string Stack =
        "   at System.Runtime.EH.DispatchEx(StackFrameIterator&, ExInfo&)\n" +
        "   at System.AppDomain.OnFirstChanceException(Object)\n" +
        "   at Mantle.Core.Lifecycle.ExitTrace.OnFirstChance(Object, FirstChanceExceptionEventArgs)\n" +
        "   at Mantle.App.Surfaces.Bar.BarWindow.OnSizeChanged(Object, SizeChangedEventArgs) in C:\\a\\mantle\\native\\src\\Mantle.App\\Surfaces\\Bar\\BarWindow.cs:line 120\n" +
        "   at WinRT.ABI.Microsoft.UI.Xaml.SizeChangedEventHandler.Do_Abi_Invoke(IntPtr, IntPtr, IntPtr)\n";

    [Fact]
    public void Frames_keep_method_names_only_and_drop_the_runtimes_dispatch_frames()
    {
        string f = ExitTrace.Frames(Stack);
        Assert.Equal("Mantle.App.Surfaces.Bar.BarWindow.OnSizeChanged(Object, SizeChangedEventArgs) | WinRT.ABI.Microsoft.UI.Xaml.SizeChangedEventHandler.Do_Abi_Invoke(IntPtr, IntPtr, IntPtr)", f);
        string many = string.Concat(Enumerable.Range(0, 40).Select(i => $"   at A.B.M{i}()\n"));
        Assert.Equal(ExitTrace.MaxFrames, ExitTrace.Frames(many).Split(" | ").Length);
        Assert.Equal("", ExitTrace.Frames(""));
    }

    [Fact]
    public void The_line_names_the_number_thread_type_hresult_and_frames_and_only_Mantles_own_words()
    {
        var e = new FileNotFoundException("Could not find file 'C:\\Users\\someone\\AppData\\Local\\Temp\\x\\look.json'.\nsecond line");
        string l = ExitTrace.Line(3, 1, e, "A.B.C()");
        Assert.Equal("exit: thrown #3 on thread 1: System.IO.FileNotFoundException (0x80070002); at A.B.C()", l);
        Assert.DoesNotContain("Users", l);
        var w = new InvalidOperationException("outer", new UnauthorizedAccessException("inner D:\\work\\f.txt"));
        Assert.Contains("(0x80131509); inner System.UnauthorizedAccessException; at (no stack)", ExitTrace.Line(1, 9, w, ""));
        Assert.Contains(": the folder <path> is gone; at (no stack)", ExitTrace.Line(1, 9, new Mantle.Core.Platform.SaidException("the folder D:\\work\\made-up is gone"), ""));
        Assert.Equal("no path here (12 ms)", ExitTrace.NoPaths("no path here (12 ms)"));
    }

    [Fact]
    public void Armed_it_writes_each_thrown_error_to_the_log_file_at_most_MaxLines_times()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-exittrace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "mantle-native.log");
        try {
            LastChance.ResetForTests();
            ExitTrace.ResetForTests();
            LastChance.Arm(file, null);
            ExitTrace.Arm("Mantle was asked to quit (--quit)");
            Assert.True(ExitTrace.Armed);
            for (int i = 0; i < ExitTrace.MaxLines + 10; i++) {
                try { throw new InvalidOperationException("the closed bar #" + i); } catch (InvalidOperationException) { }
            }
            var lines = File.ReadAllLines(file);
            Assert.EndsWith(" mantle-native: exit: tracing every error thrown from here on (Mantle was asked to quit (--quit); at most 30 lines)", lines[0]);
            var thrown = lines.Where(l => l.Contains(" mantle-native: exit: thrown #", StringComparison.Ordinal)).ToArray();
            Assert.Equal(ExitTrace.MaxLines, thrown.Length);   // other tests' errors may take some of the 30, never more
            Assert.Contains(thrown, l => Regex.IsMatch(l, @"exit: thrown #\d+ on thread \d+: System\.InvalidOperationException \(0x80131509\); at .*" + nameof(Armed_it_writes_each_thrown_error_to_the_log_file_at_most_MaxLines_times)));
            Assert.EndsWith("(the last traced line)", thrown[^1]);
        } finally {
            ExitTrace.ResetForTests();
            LastChance.ResetForTests();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    static string NativeDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));

    [Fact]
    public void The_app_arms_it_first_thing_when_it_leaves_its_loop()
    {
        string app = File.ReadAllText(Path.Combine(NativeDir(), "src", "Mantle.App", "App.xaml.cs"));
        string leave = Regex.Match(app, @"void LeaveLoop\(int code, string why\)\s*\{.*?\n    \}", RegexOptions.Singleline).Value;
        Assert.False(string.IsNullOrEmpty(leave), "no LeaveLoop in App.xaml.cs");
        int arm = leave.IndexOf("Mantle.Core.Lifecycle.ExitTrace.Arm(why);", StringComparison.Ordinal);
        Assert.True(arm >= 0, "LeaveLoop does not arm ExitTrace");
        Assert.True(arm < leave.IndexOf("UiExitGate.App.Close(why);", StringComparison.Ordinal), "ExitTrace is armed after the UI gate closes");
    }
}

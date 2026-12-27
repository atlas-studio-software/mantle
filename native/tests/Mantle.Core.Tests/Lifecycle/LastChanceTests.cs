using System;
using System.IO;
using System.Runtime.CompilerServices;
using Mantle.Core.Lifecycle;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// LastChance (lane quit-capture, EM t_21d774): a process that dies on its way out says its last words in the app log file.
/// CI run 46609759508's rest log ended at "exit: asked the app loop to end" with nothing after it.
[Collection("LastChance file")]   // one static log file: never in parallel with ExitTraceTests
public class LastChanceTests
{
    static Exception Thrown()
    {
        try { throw new InvalidOperationException("the bar\nwas closing: Made Up Title"); }
        catch (Exception e) { return e; }
    }

    [Fact]
    public void The_line_names_the_kind_the_type_the_code_and_the_top_frames_never_the_runtimes_text()
    {
        string l = LastChance.Line("unhandled exception (AppDomain, terminating)", Thrown());
        Assert.StartsWith("exit: last-chance: unhandled exception (AppDomain, terminating): System.InvalidOperationException (0x80131509); at ", l);
        Assert.DoesNotContain("Made Up Title", l);
        Assert.Contains("Mantle.Core.Platform.SaidException: the bar was closing (0x80131509)", LastChance.Line("x", new Mantle.Core.Platform.SaidException("the bar\nwas closing")));
        Assert.Contains("; at ", l);
        Assert.Contains(nameof(Thrown), l);
        Assert.DoesNotContain("\n", l);
        Assert.Equal("exit: last-chance: process exit (Program.ExitCode 0, Environment.ExitCode 0)", LastChance.Line("process exit (Program.ExitCode 0, Environment.ExitCode 0)", null));
    }

    [Fact]
    public void Write_appends_once_per_kind_to_the_file_even_while_another_handle_holds_it_open()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-lastchance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "mantle-native.log");
        try {
            LastChance.ResetForTests();
            Assert.False(LastChance.Write("before it was armed", null));
            // the app's own log keeps its handle open (MantleLog: FileShare.ReadWrite | Delete)
            using (var held = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) {
                LastChance.Arm(file, s => s.Replace("secret", "<scrubbed>"));
                Assert.True(LastChance.Write("unobserved task exception (secret)", Thrown()));
                Assert.False(LastChance.Write("unobserved task exception (secret)", Thrown()));
                Assert.True(LastChance.Write("process exit (Program.ExitCode 0, Environment.ExitCode 0)", null));
            }
            var lines = File.ReadAllLines(file);
            Assert.Equal(2, lines.Length);
            Assert.Contains(" mantle-native: exit: last-chance: unobserved task exception (<scrubbed>): System.InvalidOperationException", lines[0]);
            Assert.EndsWith(" mantle-native: exit: last-chance: process exit (Program.ExitCode 0, Environment.ExitCode 0)", lines[1]);
        } finally {
            LastChance.ResetForTests();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    static string NativeDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));

    [Fact]
    public void The_app_arms_it_and_hooks_every_last_chance_road()
    {
        string program = File.ReadAllText(Path.Combine(NativeDir(), "src", "Mantle.App", "Program.cs"));
        Assert.Contains("Mantle.Core.Lifecycle.LastChance.Arm(logFile, scrubber.Scrub);", program);
        Assert.Contains("AppDomain.CurrentDomain.UnhandledException +=", program);
        Assert.Contains("AppDomain.CurrentDomain.ProcessExit +=", program);
        Assert.Contains("LastChance.Write(\"unobserved task exception\"", program);
        string app = File.ReadAllText(Path.Combine(NativeDir(), "src", "Mantle.App", "App.xaml.cs"));
        Assert.Contains("LastChance.Write(\"WinUI unhandled exception after the exit began\"", app);
    }
}

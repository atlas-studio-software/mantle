using System.Diagnostics;
using System.Drawing;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Player;

/// <summary>
/// One test's Mantle Player: the real app over tones and pictures this test makes in its own folder. A test copy is muted by the
/// app itself, reads only the folders named here, and opens a file the way Windows does it: a second start with --open=player.
/// </summary>
internal sealed class PlayerRun : IDisposable
{
    public const string Title = "Mantle Player";
    public BarApp App { get; }
    public string Dir { get; }
    public string Music => Path.Combine(Dir, "music");
    public string Videos => Path.Combine(Dir, "videos");
    public IntPtr Hwnd { get; private set; }
    public AutomationElement Win { get; private set; } = null!;
    readonly string _top;

    public PlayerRun(string name, Action<PlayerRun>? make = null, string theme = "dark")
    {
        Host.Guard();
        _top = Path.Combine(Path.GetTempPath(), "mantle-player-uitest-" + Guid.NewGuid().ToString("N")[..8]);
        Dir = Path.Combine(_top, "sandbox");
        Directory.CreateDirectory(Music); Directory.CreateDirectory(Videos);
        make?.Invoke(this);
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-player-" + name);
        if (Directory.Exists(ud)) Directory.Delete(ud, true);                 // the last run's playlists are not this run's
        App = BarApp.Launch("player-" + name, theme, env: new Dictionary<string, string>
        {
            ["MANTLE_FILES_SANDBOX"] = Dir, ["MANTLE_PLAYER_TEST_ROOTS"] = $"music={Music};videos={Videos}",
        });
    }

    // ---- made-up media ----

    /// <summary>A quiet tone as a plain WAV file.</summary>
    public string Tone(string name, double seconds = 20, int hz = 330)
    {
        const int rate = 8000;
        int n = (int)(rate * seconds);
        string path = Path.Combine(Music, name);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2);
        for (int i = 0; i < n; i++) w.Write((short)(Math.Sin(2 * Math.PI * hz * i / rate) * 800));
        return path;
    }

    /// <summary>One flat colour as an MP4, made by Windows' own media code in a Windows PowerShell of its own.</summary>
    public string Picture(string name, int seconds = 12)
    {
        // Windows.UI.Color is not a WinRT type here: .NET keeps it in System.Runtime.WindowsRuntime, so it is there after the Add-Type
        const string script = """
            $ErrorActionPreference = 'Stop'
            Add-Type -AssemblyName System.Runtime.WindowsRuntime
            [void][Windows.Media.Editing.MediaComposition,Windows.Media.Editing,ContentType=WindowsRuntime]
            [void][Windows.Media.Editing.MediaClip,Windows.Media.Editing,ContentType=WindowsRuntime]
            [void][Windows.Storage.StorageFolder,Windows.Storage,ContentType=WindowsRuntime]
            [void][Windows.Media.Transcoding.TranscodeFailureReason,Windows.Media.Transcoding,ContentType=WindowsRuntime]
            $all = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 }
            function Wait-One($op, $type) { $m = $all | Where-Object { $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } | Select-Object -First 1; $t = $m.MakeGenericMethod($type).Invoke($null, @($op)); $t.Wait(); $t.Result }
            function Wait-Long($op, $a, $b) { $m = $all | Where-Object { $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperationWithProgress`2' } | Select-Object -First 1; $t = $m.MakeGenericMethod($a, $b).Invoke($null, @($op)); $t.Wait(); $t.Result }
            $c = New-Object Windows.Media.Editing.MediaComposition
            $c.Clips.Add([Windows.Media.Editing.MediaClip]::CreateFromColor([Windows.UI.Color]::FromArgb(255, 40, 120, 200), [TimeSpan]::FromSeconds([int]$env:PIC_SECONDS)))
            $d = Wait-One ([Windows.Storage.StorageFolder]::GetFolderFromPathAsync($env:PIC_DIR)) ([Windows.Storage.StorageFolder])
            $f = Wait-One ($d.CreateFileAsync($env:PIC_NAME)) ([Windows.Storage.StorageFile])
            $r = Wait-Long ($c.RenderToFileAsync($f)) ([Windows.Media.Transcoding.TranscodeFailureReason]) ([double])
            if ("$r" -ne 'None') { throw "the picture was not made: $r" }
            """;
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) }) psi.ArgumentList.Add(a);
        psi.Environment["PIC_DIR"] = Videos; psi.Environment["PIC_NAME"] = name; psi.Environment["PIC_SECONDS"] = seconds.ToString();
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(60000)) { p.Kill(); Assert.Fail("making the test picture took over a minute"); }
        string path = Path.Combine(Videos, name);
        Assert.IsTrue(p.ExitCode == 0 && new FileInfo(path) is { Exists: true, Length: > 0 }, "the test picture was not made: " + err.Result);
        return path;
    }

    // ---- opening and closing ----

    /// <summary>What Windows runs when somebody opens a file with Mantle Player.</summary>
    public void Send(params string[] files)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + App.Profile);
        foreach (var a in new[] { "--test", $"--profile-name={App.Profile}", $"--user-data={ud}", "--open=player" }.Concat(files.Select(f => "--play=" + f))) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Host.Track(Process.Start(psi)!);
        Assert.IsTrue(p.WaitForExit(20000), "the second start did not end");
        Assert.AreEqual(0, p.ExitCode, "the running Mantle did not take it");
    }

    public List<IntPtr> Windows() => Win32.WindowsOf(App.Proc.Id, Title);

    public void Open(params string[] files)
    {
        Send(files);
        var h = Host.Until(() => Windows() is { Count: > 0 } w ? (object)w[0] : null, 12000);
        if (h == null) { Host.Screenshot(App.Profile + "-did-not-open"); Assert.Fail("no \"" + Title + "\" window; log:\n" + Tail()); }
        Hwnd = (IntPtr)h!;
        Win = Host.Uia.FromHandle(Hwnd);
        El("player.transport", 8000);
    }

    public void Close()
    {
        Click("player.close");
        Until(() => Windows().Count == 0, "the window did not close");
        Assert.IsFalse(App.Proc.HasExited, "Mantle went with its player window");
    }

    public string Log()
    {
        var sb = new StringBuilder();
        foreach (var f in Directory.GetFiles(Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + App.Profile), "*.log").OrderBy(x => x, StringComparer.Ordinal))
        {
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(s);
            sb.Append(r.ReadToEnd());
        }
        return sb.ToString();
    }
    string Tail() => string.Join("\n", Log().Split('\n').TakeLast(25));

    // ---- finding and doing ----

    public AutomationElement? Try(string id, int ms = 0)
    {
        AutomationElement? F() { try { return Win.FindFirstDescendant(cf => cf.ByAutomationId(id)); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException || BarApp.Gone(e)) { return null; } }
        return ms <= 0 ? F() : Host.Until(F, ms, 50);
    }
    public AutomationElement El(string id, int ms = 5000) => Try(id, ms) ?? throw Failed($"no {id}");
    public string Text(string id) { try { return Try(id)?.Properties.Name.ValueOrDefault ?? ""; } catch (Exception) { return ""; } }
    public string Help(string id) { try { return Try(id)?.Properties.HelpText.ValueOrDefault ?? ""; } catch (Exception) { return ""; } }
    public double Value(string id) => El(id).Patterns.RangeValue.Pattern.Value.Value;

    AssertFailedException Failed(string why)
    {
        Host.Screenshot(App.Profile + "-failed");
        string ids = string.Join(", ", Win.FindAllDescendants().Select(e => { try { return e.Properties.AutomationId.ValueOrDefault ?? ""; } catch (Exception) { return ""; } }).Where(i => i.StartsWith("player.")));
        return new($"{why}; playing \"{Text("player.now.title")}\" at {Text("player.position")}, ids: {ids}\nlog:\n{Tail()}");
    }
    public void Until(Func<bool> f, string why, int ms = 6000) { if (!Host.Until(f, ms, 50)) throw Failed(why); }
    public void Plays(string title, string why = "it is not what plays") => Until(() => Text("player.now.title") == title && Text("player.play") == "Pause", $"{why}: wanted \"{title}\"", 10000);

    static Point Mid(AutomationElement e) { var r = e.BoundingRectangle; return new(r.X + r.Width / 2, r.Y + r.Height / 2); }
    public void Click(string id)
    {
        var was = Rectangle.Empty;
        Host.Until(() => { var b = El(id).BoundingRectangle; bool still = b == was && b.Width > 0; was = b; return still; }, 2000, 60);
        Mouse.Click(Mid(El(id)));
        Thread.Sleep(120);
    }
    public void Key(VirtualKeyShort k, params VirtualKeyShort[] with)
    {
        if (Win32.GetForegroundWindow() != Hwnd) { var r = El("player.title").BoundingRectangle; Mouse.Click(new Point(r.X + 4, r.Y + r.Height / 2)); }
        Until(() => Win32.GetForegroundWindow() == Hwnd, "the player did not come to the front");
        foreach (var m in with) Keyboard.Press(m);
        try { Keyboard.Type(k); } finally { foreach (var m in with.Reverse()) Keyboard.Release(m); }
        Thread.Sleep(80);
    }
    public Rectangle Box() => Win.BoundingRectangle;
    public void Shot(string name) { Thread.Sleep(500); Host.Screenshot("player-" + name); }

    public void Dispose()
    {
        try
        {
            string log = Log();
            Assert.IsFalse(log.Contains("UNHANDLED"), "an unhandled error in the run:\n" + Tail());
            foreach (var f in Directory.EnumerateFiles(Dir, "*", SearchOption.AllDirectories))
                Assert.IsFalse(log.Contains(Path.GetFileNameWithoutExtension(f), StringComparison.OrdinalIgnoreCase), "a file's name reached the log");
        }
        finally
        {
            App.Dispose();
            try { Directory.Delete(_top, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("the test's own folder was not removed: " + e.GetType().Name); }
        }
    }
}

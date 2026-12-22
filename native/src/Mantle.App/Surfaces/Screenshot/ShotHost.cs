using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Mantle.Core.Features.Ocr;
using Mantle.Core.Features.Screenshot;
using WinClip = global::Windows.ApplicationModel.DataTransfer;   // Mantle.App.Surfaces.Clipboard is a namespace of its own

namespace Mantle.App.Surfaces.Screenshot;

/// <summary>
/// What the app hands the screenshot feature (ScreenshotFeature.Host): plain text to the clipboard, and three ways to open
/// something. The feature decides when; in --test it opens nothing and writes nothing (dry runs), whatever is given here.
/// Every "no" is a reason in plain words that never carries a path (SHOT-414).
/// </summary>
internal sealed class ShotClipboard(Func<Action, bool> postUi) : IOcrClipboard
{
    const int Tries = 5, AgainMs = 40;
    /// Another program holding the clipboard open for a moment is normal (clipboard managers): asked again, then said.
    const int CantOpen = unchecked((int)0x800401D0);

    public async ValueTask WriteTextAsync(string text)
    {
        for (int i = 1; ; i++)
        {
            var e = await OnceAsync(text).ConfigureAwait(false);
            if (e == null) return;
            if (e.HResult != CantOpen) throw new InvalidOperationException($"Windows refused the clipboard (0x{e.HResult:X8})");
            if (i == Tries) throw new InvalidOperationException("another program is holding the clipboard; try again in a moment");
            await Task.Delay(AgainMs).ConfigureAwait(false);
        }
    }

    /// The clipboard wants the UI thread. Flush: the text stays when Mantle quits.
    Task<Exception?> OnceAsync(string text)
    {
        var done = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool sent = postUi(() => {
            try
            {
                var data = new WinClip.DataPackage();
                data.SetText(text);
                WinClip.Clipboard.SetContent(data);
                WinClip.Clipboard.Flush();
                done.TrySetResult(null);
            }
            catch (Exception e) { done.TrySetResult(e); }
        });
        if (!sent) done.TrySetException(new InvalidOperationException("Mantle is closing"));
        return done.Task;
    }
}

/// <summary>Stands in for the screen recorder in a UI test of the overlay's Record side (MANTLE_SHOT_TEST_RECORDER=1): it can
/// always start, and records nothing. Goes when native Mantle has its recorder.</summary>
internal sealed class ShotTestRecorder : IRegionRecorder
{
    public static IRegionRecorder? For(bool test) =>
        test && Environment.GetEnvironmentVariable("MANTLE_SHOT_TEST_RECORDER") == "1" ? new ShotTestRecorder() : null;

    public bool Available => true;
    public string? Why => null;
    public bool Active => false;
    public event Action? Changed { add { } remove { } }
    public ValueTask<string?> StartAsync(PickResult region) => new((string?)null);
    public ValueTask StopAsync(string why) => default;
}

/// <summary>Null = opened; else why not. Off the caller's thread: ShellExecute can take its time.</summary>
internal static class ShotOpen
{
    /// Only Windows' own snip (ms-screenclip:) is ever asked for by address.
    public static ValueTask<string?> Uri(string uri) => uri.StartsWith("ms-screenclip:", StringComparison.Ordinal)
        ? Start(() => new ProcessStartInfo(uri) { UseShellExecute = true })
        : new ValueTask<string?>("that is not an address the screenshot tool opens");

    /// The picture in the app the user opens pictures with.
    public static ValueTask<string?> File(string path) => Start(() => new ProcessStartInfo(path) { UseShellExecute = true });

    /// Its folder in File Explorer, with the picture selected.
    public static ValueTask<string?> InFolder(string path) => Start(() => new ProcessStartInfo(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{path}\"") { UseShellExecute = false });

    static ValueTask<string?> Start(Func<ProcessStartInfo> what) => new(Task.Run(() => {
        try { using var p = Process.Start(what()); return null; }
        // Process.Start puts the path in its own message; Windows' words for the code have none
        catch (Win32Exception e) { return new Win32Exception(e.NativeErrorCode).Message; }
        catch (Exception e) { return $"Windows would not open it ({e.GetType().Name})"; }
    }));
}

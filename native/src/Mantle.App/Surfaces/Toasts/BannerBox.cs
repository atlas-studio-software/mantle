using System;
using System.IO;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Mantle.App.Surfaces.Toasts;

/// <summary>A banner as a screen reader meets it: named after its app and words, said politely when it comes, and pressable
/// when a click opens something. A bare Grid has no automation peer.</summary>
internal sealed partial class BannerBox : Grid
{
    /// What a click does; null when the card opens nothing (Mantle's own).
    internal Action? Press;

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// Said once the card stands. Polite: it waits for what is being read.
    internal void Announce()
    {
        try { FrameworkElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged); }
        catch (Exception) { }   // no screen reader is listening
    }

    sealed partial class Peer(BannerBox box) : FrameworkElementAutomationPeer(box), IInvokeProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetClassNameCore() => "MantleBanner";
        protected override object? GetPatternCore(PatternInterface p) => p == PatternInterface.Invoke && box.Press != null ? this : base.GetPatternCore(p);
        public void Invoke() => box.DispatcherQueue?.TryEnqueue(() => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; box.Press?.Invoke(); });
    }
}

/// <summary>A banner's pictures: a file, or one packed into the banner as data:image (ToastsCore lets nothing else through).
/// A picture that does not open calls <c>failed</c>, on the UI thread, and the card stands without it.</summary>
internal static class BannerPicture
{
    internal static ImageSource? Of(string? src, Action failed)
    {
        if (string.IsNullOrWhiteSpace(src)) return null;
        try
        {
            var bmp = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("toasts", new BitmapImage());
            bmp.ImageFailed += (_, _) => failed();
            if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int at = src.IndexOf(";base64,", StringComparison.OrdinalIgnoreCase);
                if (at < 0) return null;
                Read(bmp, Convert.FromBase64String(src[(at + 8)..]), failed);
                return bmp;
            }
            if (Path.IsPathRooted(src)) { if (!File.Exists(src)) return null; }
            else if (!Uri.TryCreate(src, UriKind.Absolute, out var u) || u.Scheme is not ("file" or "ms-appx")) return null;
            bmp.UriSource = new Uri(src);
            return bmp;
        }
        catch (Exception) { return null; }
    }

    static async void Read(BitmapImage bmp, byte[] bytes, Action failed)
    {
        try
        {
            using var mem = new MemoryStream(bytes);
            await bmp.SetSourceAsync(mem.AsRandomAccessStream());
        }
        catch (Exception) { if (!Mantle.Core.Lifecycle.UiExitGate.App.Closed) failed(); }
    }
}

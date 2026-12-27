using System;

namespace Mantle.Core.Features.Player;

// The window's states (full screen, mini, controls that hide) and every key.
public sealed partial class PlayerModel
{
    public bool Full { get; private set; }
    public bool Mini { get; private set; }
    /// <summary>The window tells it: the maximize button shows the other word.</summary>
    public bool Maximized { get; private set; }
    public void SetMaximized(bool on) { if (on == Maximized) return; Maximized = on; Raise(PlayerPart.Window); }

    public string FullTitle => Full ? "Exit full screen (F or Esc)" : "Full screen (F)";
    public string MiniTitle => Mini ? "Back to the full window (Esc)" : "Mini player (Ctrl+M)";
    public string MaximizeTitle => Maximized ? "Restore" : "Maximize";
    /// <summary>Full screen is for video.</summary>
    public bool CanFull => Current is { IsVideo: true } && Cant is null;

    public void SetFull(bool on)
    {
        if (on == Full || _closed || (on && !CanFull)) return;
        if (on && Mini) { SetMini(false); if (Mini) return; }
        if (!Did(_window.SetFull(on))) return;
        Full = on;
        if (on) SetView(PlayerView.Now);
        IdleArm();
        Raise(PlayerPart.Window);
    }
    public void SetMini(bool on)
    {
        if (on == Mini || _closed) return;
        if (on && Full) { SetFull(false); if (Full) return; }
        if (!Did(_window.SetMini(on, Current?.IsVideo ?? false))) return;
        Mini = on;
        if (on) SetView(PlayerView.Now);
        Raise(PlayerPart.Window);
    }
    public void Minimize() => Did(_window.Minimize());
    public void ToggleMaximize() { if (Full) SetFull(false); else Did(_window.ToggleMaximize()); }
    bool Did(string? why) { if (why is null) return true; Say("The window did not change: " + why, warn: true); return false; }

    /// <summary>A window operation by its Electron name (player.window), for a command from outside. Null: done.</summary>
    public string? WindowOp(string op)
    {
        switch (op) {
            case "min": return _window.Minimize();
            case "max": return _window.ToggleMaximize();
            case "close": _window.Close(); return null;
            case "full": SetFull(true); return Full ? null : CanFull ? "the window did not change" : "full screen is for a video that is playing";
            case "unfull": SetFull(false); return Full ? "the window did not change" : null;
            case "mini": SetMini(true); return Mini ? null : "the window did not change";
            case "unmini": SetMini(false); return Mini ? "the window did not change" : null;
            default: return NoOp(op);
        }
    }
    public static string NoOp(string op) => "Mantle Player has no window action \"" + (op.Length > 20 ? op[..20] : op) + "\"";
    public static bool IsOp(string op) => op is "min" or "max" or "close" or "full" or "unfull" or "mini" or "unmini";

    // ---- controls that hide in full screen ----

    static readonly TimeSpan IdleWait = TimeSpan.FromSeconds(2.5);
    IDisposable? _idleTimer;
    /// <summary>Full screen, playing, and the mouse still: the controls and the pointer are hidden.</summary>
    public bool ControlsHidden { get; private set; }
    /// <summary>The mouse moved or a key was pressed.</summary>
    public void Stirred() => IdleArm();
    void IdleArm()
    {
        _idleTimer?.Dispose(); _idleTimer = null;
        if (ControlsHidden) { ControlsHidden = false; Raise(PlayerPart.Window); }
        if (_closed || !Full || !Playing || Menu is not null) return;
        _idleTimer = _clock.Later(IdleWait, () => {
            _idleTimer = null;
            if (_closed || !Full || !Playing || Menu is not null) return;
            ControlsHidden = true;
            Raise(PlayerPart.Window);
        });
    }

    // ---- the mouse on the picture ----

    public void VideoClick() => PlayPause();
    public void VideoDoubleClick() => SetFull(!Full);
    /// <summary>Over the volume: one notch.</summary>
    public void Wheel(int notches) { if (notches != 0) VolumeBy(0.05 * Math.Sign(notches)); }

    // ---- keys ----

    /// <summary>One key press, by Windows' virtual key. True: it was used, so the window does nothing else with it.</summary>
    public bool Key(int vk, bool ctrl = false, bool shift = false, bool alt = false, bool win = false, KeyPlace place = KeyPlace.None)
    {
        if (_closed) return false;
        IdleArm();
        if (vk == 0x1B) return Escape();
        if (alt || win) return false;
        if (SaveDialog) return false;   // the dialog has its own Enter and its own letters
        if (ctrl) {
            if (shift) return false;
            switch (vk) {
                case 'O': _window.PickFiles(); return true;
                case 'F': if (Full) SetFull(false); if (Mini) SetMini(false); _window.FocusSearch(); return true;
                case 'M': SetMini(!Mini); return true;
                default: return false;
            }
        }
        if ((place & (KeyPlace.Typing | KeyPlace.InMenu)) != 0) return false;
        bool button = (place & KeyPlace.OnButton) != 0, list = (place & KeyPlace.InList) != 0;
        if (!shift) {
            int digit = vk is >= '0' and <= '9' ? vk - '0' : vk is >= 0x60 and <= 0x69 ? vk - 0x60 : -1;
            if (digit >= 0) { if (!CanSeek) return false; SeekTo(Duration * digit / 10); return true; }
        }
        switch (vk) {
            case 0x20 when !button && !list: PlayPause(); return true;
            case 'K': PlayPause(); return true;
            case 0x25: SeekBy(-5); return true;
            case 0x27: SeekBy(5); return true;
            case 'J': SeekBy(-10); return true;
            case 'L': SeekBy(10); return true;
            case 0x26 when !list: VolumeBy(0.05); return true;
            case 0x28 when !list: VolumeBy(-0.05); return true;
            case 'M': ToggleMute(); return true;
            case 'F': if (!CanFull && !Full) return false; SetFull(!Full); return true;
            case 'N' when shift: Next(); return true;
            case 'P' when shift: Previous(); return true;
            case 0xBE when shift: StepSpeed(1); return true;
            case 0xBC when shift: StepSpeed(-1); return true;
            case 'C': ToggleSubtitles(); return true;
            case 'S': ToggleShuffle(true); return true;
            case 'R': StepRepeat(true); return true;
            case 0x24 when !button && !list: SeekTo(0); return true;
            case 0x23 when !button && !list: SeekEnd(); return true;
            default: return false;
        }
    }

    bool Escape()
    {
        if (SaveDialog) { CancelSave(); return true; }
        if (Menu is not null) { CloseMenu(); return true; }
        if (Full) { SetFull(false); return true; }
        if (Mini) { SetMini(false); return true; }
        return false;   // in a text box the window lets go of it
    }
}

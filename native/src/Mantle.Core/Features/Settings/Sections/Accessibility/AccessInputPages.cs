using System.Globalization;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

/// <summary>Accessibility > Audio.</summary>
[PageOf("accessibility")]
public static class AccessAudioPage
{
    const string P = "accessibility.audio.";
    public static PageDef Page => new("audio", "Audio")
    {
        Order = 90, Icon = "sound", Help = "Mono audio, flash the screen for sounds", Reads = Access.Reads,
        Groups =
        [
            new(null,
                Access.Status("monoAudio", P + "mono", "Mono audio", "Combine the left and right channels into one", (v, _) => Access.OnOff(v), "mono audio one channel left right", "easeofaccess-audio"),
                Access.Choice("flashScreen", P + "flash", "Flash my screen during audio notifications", "For when you cannot hear a notification sound",
                    [new("off", "No flash"), new("title", "Flash the title bar of the active window"), new("window", "Flash the active window"), new("display", "Flash the entire screen")],
                    "flash screen visual notification deaf sound sentry")),
        ],
    };
}

/// <summary>Accessibility > Captions.</summary>
[PageOf("accessibility")]
public static class AccessCaptionsPage
{
    const string P = "accessibility.captions.";
    public static PageDef Page => new("captions", "Captions")
    {
        Order = 100, Icon = "captions", Help = "Live captions and caption style", Reads = Access.Reads,
        Groups =
        [
            new(null,
                Access.Tool("liveCaptions", P + "live", "Live captions", "Captions for any audio playing on this PC. Windows logo key + Ctrl + L starts it", "Live captions are running",
                    "subtitles closed captions live captions", "easeofaccess-closedcaptioning"),
                Access.Status("captionStyle", P + "style", "Caption style", "The font, colours and background of captions", (_, _) => "Kept by Windows", "caption style font colour subtitles")),
        ],
    };
}

/// <summary>Accessibility > Speech: this person's voice instead of the keyboard.</summary>
[PageOf("accessibility")]
public static class AccessSpeechPage
{
    const string P = "accessibility.speech.";
    public static PageDef Page => new("speech", "Speech")
    {
        Order = 110, Icon = "microphone", Help = "Voice access and voice typing", Reads = Access.Reads,
        Groups =
        [
            new(null,
                Access.Tool("voiceAccess", P + "voice-access", "Voice access", "Control this PC and type with your voice", "Voice access is running", "voice control speech recognition dictation", "easeofaccess-speechrecognition"),
                Access.Status("voiceTyping", P + "voice-typing", "Voice typing", "Type with your voice in any text box", (_, _) => "Windows logo key + H", "dictation win h voice typing")),
        ],
    };
}

/// <summary>Accessibility > Keyboard.</summary>
[PageOf("accessibility")]
public static class AccessKeyboardPage
{
    const string P = "accessibility.keyboard.";
    const string PrintInfo = "Mantle's own screenshot overlay answers Print Screen while its Screenshots feature is on (Settings > Mantle); this is what Windows does with the key only when Mantle lets it through";

    public static PageDef Page => new("keyboard", "Keyboard")
    {
        Order = 120, Icon = "keyboard", Help = "Sticky, Filter and Toggle keys, on-screen keyboard, Print Screen", Reads = Access.Reads,
        Groups =
        [
            new("Sticky keys",
                Access.Toggle("stickyOn", P + "sticky", "Sticky keys", "Press one key at a time for shortcuts like Ctrl + C", "sticky keys shift five times", "easeofaccess-keyboard"),
                Access.Toggle("stickyShortcut", P + "sticky-shortcut", "Keyboard shortcut for Sticky keys", "Press Shift five times to turn Sticky keys on or off. Off also stops its prompt popping up mid-game", "shift 5 times sticky keys popup game"),
                Access.Toggle("stickyIndicator", P + "sticky-indicator", "Show the Sticky keys icon on the taskbar", null, "sticky keys icon"),
                Access.Toggle("stickyLock", P + "sticky-lock", "Lock shortcut keys when pressed twice in a row", null, "sticky keys lock"),
                Access.Toggle("stickyTwoKeysOff", P + "sticky-two-keys", "Turn off Sticky keys when two keys are pressed at the same time", null, "sticky keys two keys"),
                Access.Toggle("stickySound", P + "sticky-sound", "Play a sound when shortcut keys are pressed and released", null, "sticky keys sound")),
            new("Filter keys",
                Access.Toggle("filterOn", P + "filter", "Filter keys", "Ignore brief or repeated keystrokes", "filter keys bounce keys slow keys repeat"),
                Access.Toggle("filterShortcut", P + "filter-shortcut", "Keyboard shortcut for Filter keys", "Hold the right Shift key for eight seconds to turn Filter keys on or off", "right shift eight seconds filter keys"),
                Access.Toggle("filterIndicator", P + "filter-indicator", "Show the Filter keys icon on the taskbar", null, "filter keys icon"),
                Access.Toggle("filterBeep", P + "filter-beep", "Beep when keys are pressed or accepted", null, "filter keys beep")),
            new("Toggle keys",
                Access.Toggle("toggleOn", P + "toggle", "Toggle keys", "Play a sound when you press Caps Lock, Num Lock or Scroll Lock", "toggle keys caps lock num lock sound"),
                Access.Toggle("toggleShortcut", P + "toggle-shortcut", "Keyboard shortcut for Toggle keys", "Hold Num Lock for five seconds to turn Toggle keys on or off", "num lock five seconds toggle keys")),
            new("On-screen keyboard, access keys, and Print screen",
                Access.Tool("osk", P + "osk", "On-screen keyboard", "Type with a mouse, a pen or touch. Windows logo key + Ctrl + O starts it", "The on-screen keyboard is open", "on screen keyboard osk touch keyboard"),
                Access.Toggle("oskSignIn", P + "osk-sign-in", "Start the on-screen keyboard after sign-in", "Every time you sign in to Windows", "osk startup sign in"),
                Access.Toggle("accessKeys", P + "access-keys", "Underline access keys", "Underline the letter that picks a menu item or button with Alt, even when Alt is not pressed", "access keys underline alt menu"),
                Access.Toggle("printScreen", P + "print-screen", "Use the Print screen key to open Windows' screen capture", "Windows' own Snipping overlay", "print screen prtsc snipping screenshot key",
                    search: "Use the Print screen key to open screen capture", info: PrintInfo)),
            new("Notification preferences",
                Access.Toggle("shortcutWarning", P + "shortcut-warning", "Show a warning message when turning on Sticky, Filter or Toggle keys from the keyboard", null, "warning message shortcut keys",
                    search: "Show a warning when turning on Sticky, Filter or Toggle keys"),
                Access.Toggle("shortcutSound", P + "shortcut-sound", "Make a sound when turning Sticky, Filter or Toggle keys on or off from the keyboard", null, "sound shortcut keys",
                    search: "Make a sound when turning Sticky, Filter or Toggle keys on or off")),
        ],
    };
}

/// <summary>Accessibility > Mouse: the number keys as a mouse.</summary>
[PageOf("accessibility")]
public static class AccessMousePage
{
    const string P = "accessibility.mouse.";
    public static PageDef Page => new("mouse", "Mouse")
    {
        Order = 130, Icon = "mouse", Help = "Mouse keys", Reads = Access.Reads,
        Groups =
        [
            new("Mouse keys",
                Access.Toggle("mouseKeysOn", P + "keys", "Mouse keys", "Move the mouse pointer with the number keys", "mouse keys numeric keypad number pad move pointer", "easeofaccess-mouse"),
                Access.Toggle("mouseKeysShortcut", P + "keys-shortcut", "Keyboard shortcut for Mouse keys", "Left Alt + left Shift + Num Lock turns Mouse keys on or off", "alt shift num lock mouse keys"),
                Access.Toggle("mouseKeysIndicator", P + "keys-indicator", "Show the Mouse keys icon on the taskbar", null, "mouse keys icon"),
                Access.Toggle("mouseKeysNumLock", P + "keys-num-lock", "Only use Mouse keys when Num Lock is on", null, "mouse keys num lock"),
                Access.Toggle("mouseKeysModifiers", P + "keys-modifiers", "Hold Ctrl to speed up and Shift to slow down", null, "mouse keys ctrl shift speed"),
                Access.Slider("mouseKeysSpeed", P + "keys-speed", "Mouse keys speed", "The top speed of the pointer", 10, 360, "mouse keys speed") with { Step = 10 },
                Access.Slider("mouseKeysAccel", P + "keys-acceleration", "Mouse keys acceleration", "The time the pointer takes to reach top speed", 1000, 5000, "mouse keys acceleration") with
                {
                    Step = 100, Format = v => (v / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " s",
                }),
        ],
    };
}

/// <summary>Accessibility > Eye control.</summary>
[PageOf("accessibility")]
public static class AccessEyeControlPage
{
    public static PageDef Page => new("eye-control", "Eye control")
    {
        Order = 140, Icon = "eye", Help = "Control the pointer with an eye tracker", Reads = Access.Reads,
        Groups =
        [
            new(null, Access.Status("eyeControl", "accessibility.eye-control.state", "Eye control", "Use an eye tracker to control the mouse, type and speak", (_, _) => "Needs an eye tracker",
                "eye tracker eye control gaze", "easeofaccess-eyecontrol")),
        ],
    };
}

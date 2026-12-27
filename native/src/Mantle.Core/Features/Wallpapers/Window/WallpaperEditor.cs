using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Wallpapers.Window;

public enum WallpaperFieldKind { Slider, Check, List, Colour, Text, Button, Label, Unknown }

/// <summary>The settings of one wallpaper. It stays the same object for as long as that wallpaper has the focus, so its controls are built once.</summary>
public sealed class WallpaperEditor
{
    public const string Title = "Customise", ResetText = "Reset", ResetTip = "Back to the wallpaper's own defaults";
    /// A dragged slider is sent at most this often.
    public static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(100);

    internal readonly IWallpaperShelf Shelf;
    internal readonly WallpaperLanes Lanes;
    internal readonly Action Kept;
    readonly Action _reset;

    internal WallpaperEditor(string id, WallpaperPropSet? set, IReadOnlyDictionary<string, IReadOnlyList<string>>? options, string trouble,
        IWallpaperShelf shelf, WallpaperLanes lanes, Action kept, Action reset)
    {
        (Id, Shelf, Lanes, Kept, _reset) = (id, shelf, lanes, kept, reset);
        Trouble = WallpaperWords.Sentence(trouble);
        Fields = set?.Props.Select(p => new WallpaperField(this, p, set.Values[p.Name], options?.GetValueOrDefault(p.Name))).ToArray() ?? Array.Empty<WallpaperField>();
    }

    public string Id { get; }
    /// Why some or all of it is missing, "" when nothing is.
    public string Trouble { get; }
    public IReadOnlyList<WallpaperField> Fields { get; }
    /// The Reset button is waiting for its answer.
    public bool Resetting { get; internal set; }

    /// <summary>Every setting back to the wallpaper's own. A new editor follows.</summary>
    public void Reset() => _reset();

    internal void Leave() { foreach (var f in Fields) f.Leave(); }
    internal void Drop() { foreach (var f in Fields) f.Drop(); }
}

/// <summary>One setting. The view gives it what he does; <see cref="Changed"/> says to draw its words again (never its control's value).</summary>
public sealed partial class WallpaperField
{
    readonly WallpaperEditor _editor;
    readonly WallpaperProp _p;
    JsonNode? _next;
    bool _waiting, _unsaved;
    int _turn;

    internal WallpaperField(WallpaperEditor editor, WallpaperProp p, JsonNode? value, IReadOnlyList<string>? files)
    {
        (_editor, _p) = (editor, p);
        Files = p.Type == "folderDropdown";
        Kind = p.Type switch {
            "slider" => WallpaperFieldKind.Slider, "checkbox" => WallpaperFieldKind.Check, "dropdown" or "scalerDropdown" or "folderDropdown" => WallpaperFieldKind.List,
            "color" => WallpaperFieldKind.Colour, "textbox" => WallpaperFieldKind.Text, "button" => WallpaperFieldKind.Button, "label" => WallpaperFieldKind.Label, _ => WallpaperFieldKind.Unknown,
        };
        string said = Loose.Text(value);
        Items = Files ? files ?? Array.Empty<string>() : p.Items;
        Step = p.Step > 0 ? p.Step : 1;
        switch (Kind) {
            case WallpaperFieldKind.Slider: Number = Math.Clamp(Num(value) ?? p.Min, p.Min, Math.Max(p.Min, p.Max)); break;
            case WallpaperFieldKind.Check: On = value is JsonValue v && (v.TryGetValue(out bool b) ? b : Num(value) is double n ? n != 0 : said != ""); break;
            case WallpaperFieldKind.List: Index = Files ? Items.ToList().IndexOf(said) : Num(value) is double i && i >= 0 && i < Items.Count ? (int)i : -1; break;
            case WallpaperFieldKind.Colour: Text = ColourRe().IsMatch(said) ? said : "#000000"; break;
            case WallpaperFieldKind.Text: Text = said; break;
            case WallpaperFieldKind.Button: Text = said != "" ? said : "Run"; break;
            case WallpaperFieldKind.Label: Text = said != "" ? said : p.Text != "" ? p.Text : p.Name; break;
            default: Text = "not supported"; break;
        }
        // A label is only its text.
        Label = Kind == WallpaperFieldKind.Label ? "" : p.Text != "" ? p.Text : p.Name;
        Help = Kind == WallpaperFieldKind.Unknown ? $"Mantle does not know the \"{p.Type}\" kind of setting, so this one cannot be changed here." : p.Help;
        Enabled = Kind != WallpaperFieldKind.Unknown && (Kind != WallpaperFieldKind.List || Items.Count > 0);
        Nothing = Kind == WallpaperFieldKind.List && Items.Count == 0 ? Files ? "No files in " + (p.Folder == "" ? "its folder" : p.Folder) : "No choices" : "";
    }

    public string Name => _p.Name;
    public WallpaperFieldKind Kind { get; }
    public string Label { get; }
    public string Help { get; }
    public bool Enabled { get; }
    public double Min => _p.Min;
    public double Max => Math.Max(_p.Min, _p.Max);
    public double Step { get; }
    /// A list's choices, and what to show in it when there are none.
    public IReadOnlyList<string> Items { get; }
    public string Nothing { get; }
    bool Files { get; }

    /// Its value now, as its kind has it. <see cref="Index"/> -1 = none of the choices.
    public double Number { get; private set; }
    public bool On { get; private set; }
    public int Index { get; private set; } = -1;
    public string Text { get; private set; } = "";

    /// A slider's value in words, at most two decimals.
    public string Shown => Math.Round(Number, 2, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture);
    /// Why his last change did not work, "" when it did.
    public string Error { get; private set; } = "";
    public event Action? Changed;

    /// <summary>The slider moved. The desktop follows; nothing is saved until <paramref name="done"/>, when he lets go (or for each arrow key).</summary>
    public void Slide(double to, bool done)
    {
        Number = Math.Clamp(to, Min, Max);
        Send(JsonValue.Create(Number), done);
        Changed?.Invoke();
    }

    /// <summary>The colour moved in the picker, "#rrggbb"; <paramref name="done"/> = it is his choice.</summary>
    public void Colour(string to, bool done) { Text = to; Send(JsonValue.Create(to), done); }
    public void Check(bool on) { On = on; Send(JsonValue.Create(on), true); }
    public void Choose(int index)
    {
        if (index < 0 || index >= Items.Count || index == Index) return;
        Index = index;
        Send(Files ? JsonValue.Create(Items[index]) : JsonValue.Create(index), true);
    }
    /// <summary>He left the text box, or pressed Enter in it.</summary>
    public void Type(string text) { if (text == Text) return; Text = text; Send(JsonValue.Create(text), true); }
    public void Press() => Send(JsonValue.Create(true), true);

    void Send(JsonNode? v, bool done)
    {
        if (!Enabled) return;
        if (done) { _turn++; (_waiting, _unsaved, _next) = (false, false, null); Go(v, save: true); return; }
        (_next, _unsaved) = (v, true);
        if (_waiting) return;
        _waiting = true;
        int turn = _turn;
        _editor.Lanes.Later(WallpaperEditor.Pace, () => {
            if (turn != _turn || !_waiting) return;
            _waiting = false;
            Go(_next, save: false);
        });
    }

    /// The controls go away: a drag that never ended is kept as he left it.
    internal void Leave() { if (_unsaved) Send(_next, done: true); }
    internal void Drop() { _turn++; (_waiting, _unsaved, _next) = (false, false, null); }

    void Go(JsonNode? v, bool save)
    {
        v = v?.DeepClone();          // a node is read on another thread while he drags on
        _editor.Lanes.Quick(() => {
            WallpaperAnswer a;
            try { a = _editor.Shelf.SetProp(_editor.Id, Name, v, save); }
            catch (Exception e) {
                _editor.Lanes.Log?.Invoke("a wallpaper setting: " + e.GetType().Name);
                a = WallpaperAnswer.No("something went wrong inside Mantle, so this was not changed");
            }
            _editor.Lanes.Ui(() => {
                string say = WallpaperWords.Sentence(a.Reason);
                if (say != Error) { Error = say; Changed?.Invoke(); }
                if (save) _editor.Kept();
            });
        });
    }

    static double? Num(JsonNode? v) => double.TryParse(Loose.Text(v), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : null;

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex ColourRe();
}

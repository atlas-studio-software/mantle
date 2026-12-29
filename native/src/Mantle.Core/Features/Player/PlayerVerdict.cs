using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Player;

/// <summary>What this Windows can really open. null = it could not be asked: the file is then tried, and its own error is shown.</summary>
public interface IPlayerWindows
{
    bool? Opens(string container);
    bool? Decodes(string codec);
}

public enum PlayState
{
    /// <summary>It plays (Reason may still name a track that does not).</summary>
    Play,
    /// <summary>The picture plays and the sound does not.</summary>
    Partial,
    No,
    /// <summary>Not known: Windows tries it and its error is shown.</summary>
    Try,
}

public readonly record struct Verdict(PlayState State, string? Reason, string? Way);

/// <summary>Can it play, and the words when it cannot (lib/features/_player-probe.js#verdict).</summary>
public static partial class PlayerVerdict
{
    public const string Way = "Open it with another app, or skip to the next item";
    /// <summary>Our own number beside Windows' four: nothing is wrong with the file, the PC has nothing to play sound on.</summary>
    public const int NoSoundDevice = 5;
    /// <summary>The line over a file that runs without sound because the PC has nothing to play it on.</summary>
    public const string RunsSilent = "There is no sound: no speakers or headphones are connected. It comes back with the next file you open after you plug some in";
    /// <summary>What helps after an error with this number.</summary>
    public static string WayOut(int code) => code == NoSoundDevice ? "Plug some in, or turn a sound device on in Windows' Sound settings, then open it again" : Way;

    /// <param name="builtInText">The window can show subtitles that are inside the file, so they are not named as missing.</param>
    public static Verdict Of(MediaProbe p, IPlayerWindows windows, bool builtInText = false)
    {
        if (p.Container == MediaProbe.Unreadable) return new(PlayState.No, "The file can't be opened: " + p.Note, Way);
        if (p.Container == MediaProbe.Unknown) return new(PlayState.Try, null, null);
        var vids = p.Tracks.Where(t => t.Type == TrackType.Video).ToList();
        var auds = p.Tracks.Where(t => t.Type == TrackType.Audio).ToList();
        if (windows.Opens(p.Container) == false) {
            var inside = vids.Concat(auds).ToList();
            return new(PlayState.No, "Mantle Player can't open " + p.Label + " files" + (inside.Count > 0 ? " (inside: " + Names(inside) + ")" : "")
                + (p.Container == "ogg" ? ". Install \"Web Media Extensions\" from the Microsoft Store" : ""), Way);
        }
        // A codec Mantle has no name for may still be one Windows knows: it is tried, never refused.
        bool Ok(MediaTrack t) => t.Codec is null || windows.Decodes(t.Codec) != false;
        var badV = vids.Where(t => !Ok(t)).ToList();
        var badA = auds.Where(t => !Ok(t)).ToList();
        if (vids.Count > 0 && badV.Count == vids.Count) return new(PlayState.No, "This PC can't decode its video: " + Names(badV) + How(badV), Way);
        bool noSound = auds.Count > 0 && badA.Count == auds.Count;
        if (vids.Count == 0 && noSound) return new(PlayState.No, "Mantle Player can't decode its sound: " + Names(badA) + How(badA), Way);
        var notes = new List<string>();
        if (noSound) notes.Add("No sound: its audio is " + Names(badA) + ", which Mantle Player can't decode");
        else if (badA.Count > 0) notes.Add(badA.Count + " of its sound tracks (" + Names(badA) + ") can't play");
        var text = p.Tracks.Where(t => t.Type == TrackType.Text && t.Codec != "webvtt").ToList();
        if (text.Count > 0 && !builtInText) notes.Add("Its built-in subtitles (" + Names(text) + ") can't be shown yet; a .srt or .vtt file with the same name can");
        return new(noSound ? PlayState.Partial : PlayState.Play, notes.Count > 0 ? string.Join(". ", notes) : null, null);
    }

    static string Names(IEnumerable<MediaTrack> ts) => string.Join(" and ", ts.Select(t => t.Label).Distinct());
    static string How(IEnumerable<MediaTrack> ts) =>
        ts.Select(t => t.Codec is not null && PlayerFormats.Codecs.TryGetValue(t.Codec, out var c) ? c.How : null).FirstOrDefault(h => h is not null) is { } how ? ". " + how : "";

    /// <summary>
    /// An error while playing, in words with what the probe saw. <paramref name="code"/> is Windows' MediaPlayerError, which counts as the web's
    /// does: 1 stopped, 2 reading, 3 decoding, 4 not supported; or <see cref="NoSoundDevice"/>.
    /// </summary>
    public static string ErrorWords(int code, string? message, MediaProbe? p)
    {
        string c = p?.Label ?? "file";
        var tr = p?.Tracks.Where(t => t.Type != TrackType.Text).Select(t => t.Label).ToList();
        string inside = tr is { Count: > 0 } ? " (" + string.Join(", ", tr) + ")" : "";
        string file = p is null ? "this file" : "this " + c + " file";
        if (code == NoSoundDevice) return "No speakers or headphones are connected";
        if (code == 2) return "The file could not be read to the end (it may be on a drive that went away)";
        if (code == 3) return "Part of " + file + " is damaged or uses a variant this PC can't decode" + inside;
        if (code == 4) return p?.Container == MediaProbe.Unknown
            ? "This isn't a video or music format Mantle Player knows" + (p.Note is null ? "" : " (" + p.Note + ")")
            : "Mantle Player can't play " + file + inside;
        string m = Spaces().Replace(Codes().Replace(message ?? "", " "), " ").Trim(' ', ':', '.', '(', ')');
        if (m.Contains("could not be found", StringComparison.OrdinalIgnoreCase) && m.Contains("error code", StringComparison.OrdinalIgnoreCase)) m = "";
        return "It stopped with an error" + (m.Length > 0 ? ": " + (m.Length > 120 ? m[..120] : m) : "");
    }

    [GeneratedRegex(@"0x[0-9a-fA-F]+|\b[A-Z][A-Z0-9_]{5,}\b(: ?)?|\bHRESULT\b")] private static partial Regex Codes();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}

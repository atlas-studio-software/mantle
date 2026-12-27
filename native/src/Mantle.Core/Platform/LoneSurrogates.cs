using System;
using System.Globalization;

namespace Mantle.Core.Platform;

/// <summary>
/// Half a character in a line from the sidecar (SC-008). Windows lets a window title or a file name hold one half of a
/// UTF-16 pair; the sidecar writes it as a <c>\ud83d</c> escape so nothing is lost. System.Text.Json parses that line but
/// throws the moment the text is read, so one odd title would take the whole window list with it. Each such half becomes
/// U+FFFD before the line is parsed. Whole pairs and an escaped backslash before a <c>u</c> are left as they are.
/// </summary>
public static class LoneSurrogates
{
    /// <summary>The same line, or a copy with every unpaired half replaced. A line without one costs a search only.</summary>
    public static string Clean(string json)
    {
        if (json.IndexOf("\\ud", StringComparison.OrdinalIgnoreCase) < 0) return json;
        char[]? copy = null;
        for (int i = 0; i + 1 < json.Length;) {
            if (json[i] != '\\') { i++; continue; }
            int code = Escape(json, i);
            if (code < 0) { i += 2; continue; }                       // \\, \n, \" ... : two characters, one mark
            if (code is < 0xD800 or > 0xDFFF) { i += 6; continue; }
            if (code < 0xDC00 && Escape(json, i + 6) is >= 0xDC00 and <= 0xDFFF) { i += 12; continue; }
            copy ??= json.ToCharArray();
            "fffd".CopyTo(copy.AsSpan(i + 2));
            i += 6;
        }
        return copy == null ? json : new string(copy);
    }

    /// The value of a \uXXXX escape at this place, or -1.
    static int Escape(string s, int i) =>
        i + 6 <= s.Length && s[i] == '\\' && s[i + 1] == 'u'
        && int.TryParse(s.AsSpan(i + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int v) ? v : -1;
}

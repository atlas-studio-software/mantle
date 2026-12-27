using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Updates;

/// <summary>A release number, 1.2.3 with an optional -pre part (lib/updater.js parseVersion, compareVersions, safeTag).</summary>
public sealed partial record UpdateVersion(int Major, int Minor, int Patch, string Pre) : IComparable<UpdateVersion>
{
    [GeneratedRegex(@"^v?(\d{1,9})\.(\d{1,9})\.(\d{1,9})(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z.-]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Shape();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+\-/]{0,99}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Tag();

    /// "v1.2.3", "1.2.3-beta.1", "1.2.3+build"; null for anything else.
    public static UpdateVersion? Parse(string? text)
    {
        if (text is null || Shape().Match(text.Trim()) is not { Success: true } m) return null;
        int N(int g) => int.Parse(m.Groups[g].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);
        return new UpdateVersion(N(1), N(2), N(3), m.Groups[4].Value);
    }

    /// Release order: a -pre part comes before the plain number; its parts compare as numbers, a number before a word.
    public int CompareTo(UpdateVersion? other)
    {
        if (other is null) return 1;
        int c = Major.CompareTo(other.Major);
        if (c == 0) c = Minor.CompareTo(other.Minor);
        if (c == 0) c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        if (Pre.Length == 0 || other.Pre.Length == 0) return Math.Sign(other.Pre.Length - Pre.Length);
        string[] a = Pre.Split('.'), b = other.Pre.Split('.');
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            c = Part(a[i], b[i]);
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }

    static int Part(string a, string b)
    {
        bool na = a.All(char.IsAsciiDigit), nb = b.All(char.IsAsciiDigit);
        if (na != nb) return na ? -1 : 1;
        if (!na) return Math.Sign(string.CompareOrdinal(a, b));
        a = a.TrimStart('0'); b = b.TrimStart('0');
        return a.Length != b.Length ? a.Length.CompareTo(b.Length) : Math.Sign(string.CompareOrdinal(a, b));
    }

    /// Is this a tag name Mantle will use (put in an address, on a banner, in its settings)?
    public static bool SafeTag(string? tag) => tag is not null && Tag().IsMatch(tag) && !tag.Contains("..", StringComparison.Ordinal)
        && !tag.EndsWith(".lock", StringComparison.Ordinal) && tag[^1] is not ('/' or '.');
}

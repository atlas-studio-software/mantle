using System.Text;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>A short name for an item that must not carry its own (an app's id, a language's tag, a voice's path), the letters
/// Electron's sections make of it (keyOf): "k" and a hash in 0-9a-z. Same text, same key, on every start.</summary>
public static class HashKey
{
    public static string Of(string text)
    {
        uint x = 5381;
        foreach (var rune in text.EnumerateRunes()) x = unchecked(x * 33) ^ (uint)rune.Value;
        if (x == 0) return "k0";
        var s = new StringBuilder();
        for (; x > 0; x /= 36) s.Insert(0, "0123456789abcdefghijklmnopqrstuvwxyz"[(int)(x % 36)]);
        return "k" + s;
    }
}

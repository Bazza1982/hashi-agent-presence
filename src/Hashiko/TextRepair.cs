using System;
using System.Collections.Generic;
using System.Text;

namespace Hashiko;

/// <summary>
/// Repairs text that was decoded with the legacy Windows-1252 code page and
/// stored again as UTF-8 ("double encoding" / mojibake).
///
/// This is exactly what happens when a UTF-8 JSON file is rewritten by a tool
/// that reads bytes as ANSI: "微笑" becomes "å¾®ç¬‘", and the bytes 0x80-0x9F
/// turn into the typographic characters cp1252 maps them to (œ euro quotes...).
/// The damage is reversible: map every character back to its cp1252 byte and
/// decode the result as UTF-8.
///
/// The repair is deliberately conservative — it only returns a different string
/// when the byte round-trip is valid UTF-8 *and* yields CJK/kana text, so real
/// Chinese or Japanese content is never mangled by it.
/// </summary>
public static class TextRepair
{
    /// <summary>cp1252 byte -> unicode character, for the 0x80-0x9F block.</summary>
    private static readonly Dictionary<byte, char> HighMap = new()
    {
        [0x80] = '\u20AC', [0x82] = '\u201A', [0x83] = '\u0192', [0x84] = '\u201E',
        [0x85] = '\u2026', [0x86] = '\u2020', [0x87] = '\u2021', [0x88] = '\u02C6',
        [0x89] = '\u2030', [0x8A] = '\u0160', [0x8B] = '\u2039', [0x8C] = '\u0152',
        [0x8E] = '\u017D', [0x91] = '\u2018', [0x92] = '\u2019', [0x93] = '\u201C',
        [0x94] = '\u201D', [0x95] = '\u2022', [0x96] = '\u2013', [0x97] = '\u2014',
        [0x98] = '\u02DC', [0x99] = '\u2122', [0x9A] = '\u0161', [0x9B] = '\u203A',
        [0x9C] = '\u0153', [0x9E] = '\u017E', [0x9F] = '\u0178',
    };

    private static readonly Dictionary<char, byte> Reverse = BuildReverse();
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private static Dictionary<char, byte> BuildReverse()
    {
        var map = new Dictionary<char, byte>(256);
        // 0x00-0xFF map to themselves except where cp1252 remaps them below
        for (var b = 0; b <= 0xFF; b++)
            map[(char)b] = (byte)b;
        foreach (var (b, ch) in HighMap)
            map[ch] = b;
        return map;
    }

    /// <summary>
    /// Returns the decoded text when <paramref name="value"/> is mojibake,
    /// otherwise the original string unchanged.
    /// </summary>
    public static string Fix(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value ?? "";
        if (IsClean(value)) return value;

        var bytes = new byte[value.Length];
        for (var i = 0; i < value.Length; i++)
        {
            if (!Reverse.TryGetValue(value[i], out var b))
                return value;                    // real CJK/emoji: not damage
            bytes[i] = b;
        }

        string decoded;
        try
        {
            decoded = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return value;                        // not a valid UTF-8 byte run
        }

        return HasCjk(decoded) ? decoded : value;
    }

    /// <summary>True when the string already contains real CJK/kana text.</summary>
    public static bool IsClean(string value) => HasCjk(value);

    private static bool HasCjk(string text)
    {
        foreach (var ch in text)
        {
            if ((ch >= '\u3000' && ch <= '\u303F') ||
                (ch >= '\u3040' && ch <= '\u30FF') ||
                (ch >= '\u3400' && ch <= '\u4DBF') ||
                (ch >= '\u4E00' && ch <= '\u9FFF') ||
                (ch >= '\uFF00' && ch <= '\uFFEF'))
                return true;
        }
        return false;
    }
}

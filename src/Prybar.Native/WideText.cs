using System.Globalization;
using System.Text;

namespace Prybar.Native;

/// <summary>
/// Tells text in UTF-16 from other bytes. Nearly every two bytes are some character, so the bytes of a function look like a
/// row of Chinese signs. In a real text the letters belong to one language, and most Chinese and Korean signs are common ones.
/// </summary>
internal static class WideText
{
    /// <summary>
    /// The code page of each language of East Asia, and which of its signs are the common ones, by the first byte and
    /// the lowest second one. These standards begin with the signs that are in daily use.
    /// </summary>
    private static readonly (Encoding Encoding, byte First, byte Last, byte Second)[] EastAsian =
    [
        (PageOf(932), 0x82, 0x97, 0x40), // Japanese, with its own letters
        (PageOf(936), 0xB0, 0xD7, 0xA1), // Simplified Chinese
        (PageOf(950), 0xA4, 0xC6, 0x40), // Traditional Chinese
        (PageOf(949), 0xB0, 0xC8, 0xA1), // Korean
    ];

    public static bool CanBeOneLanguage(ReadOnlySpan<char> text)
    {
        var signs = 0;
        string? script = null;
        var letters = new List<Rune>();
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.IsAscii)
                continue;
            if (Rune.GetUnicodeCategory(rune) is not (<= UnicodeCategory.OtherLetter or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark))
            {
                signs++;
                continue;
            }
            if (IsEastAsian(rune.Value))
            {
                letters.Add(rune);
                continue;
            }
            var name = ScriptOf(rune.Value);
            if (script is not null && name != script)
                return false;
            script = name;
        }
        // Text can have some signs, such as arrows, but does not consist of them.
        if (signs * 2 > text.Length || (letters.Count > 0 && script is not null))
            return false;
        return letters.Count == 0 || Array.Exists(EastAsian, page => IsIn(page, letters));
    }

    private static bool IsIn((Encoding Encoding, byte First, byte Last, byte Second) page, List<Rune> letters)
    {
        var common = 0;
        Span<char> chars = stackalloc char[2];
        Span<byte> bytes = stackalloc byte[8];
        foreach (var letter in letters)
        {
            var count = page.Encoding.GetBytes(chars[..letter.EncodeToUtf16(chars)], bytes);
            if (count == 0)
                return false;
            if (count == 2 && bytes[0] >= page.First && bytes[0] <= page.Last && bytes[1] >= page.Second)
                common++;
        }
        return common * 4 >= letters.Count * 3;
    }

    /// <summary>The signs of China, Japan and Korea, which stand together in one text.</summary>
    private static bool IsEastAsian(int c) => c is (>= 0x1100 and <= 0x11FF) or (>= 0x2E80 and <= 0x9FFF) or (>= 0xA960 and <= 0xA97F) or (>= 0xAC00 and <= 0xD7FF) or (>= 0xF900 and <= 0xFAFF) or (>= 0xFF00 and <= 0xFFEF) or >= 0x20000;

    /// <summary>The larger ones by name. The others have a block of 128 characters each.</summary>
    private static string ScriptOf(int c) => c switch
    {
        < 0x370 or (>= 0x1E00 and <= 0x1EFF) => "Latin", // With the accents that follow their letter
        < 0x400 or (>= 0x1F00 and <= 0x1FFF) => "Greek",
        < 0x530 => "Cyrillic",
        (>= 0x590 and < 0x600) or (>= 0xFB1D and < 0xFB50) => "Hebrew",
        (>= 0x600 and < 0x780) or (>= 0xFB50 and < 0xFE00) or (>= 0xFE70 and < 0xFF00) => "Arabic",
        _ => (c >> 7).ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>A character that the page does not have gives no bytes.</summary>
    private static Encoding PageOf(int number) =>
        CodePagesEncodingProvider.Instance.GetEncoding(number, new EncoderReplacementFallback(""), DecoderFallback.ReplacementFallback)!;
}

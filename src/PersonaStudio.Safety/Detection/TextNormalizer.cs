using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PersonaStudio.Safety.Detection;

/// <summary>Normalises text before pattern matching, folding common obfuscation.</summary>
internal static partial class TextNormalizer
{
    /// <summary>Lower-case, Unicode-compatibility form, zero-width characters removed, whitespace collapsed.</summary>
    public static string Normalize(string text)
    {
        var folded = text.Normalize(NormalizationForm.FormKC).ToLower(CultureInfo.InvariantCulture);
        folded = ZeroWidth().Replace(folded, string.Empty);
        folded = folded.Replace('’', '\'').Replace('‘', '\'');
        return Whitespace().Replace(folded, " ").Trim();
    }

    /// <summary>
    /// Second pass for word lists: leetspeak folded and letters separated by dots/dashes/spaces joined
    /// ("t.e.e.n", "t e e n", "t33n" → "teen").
    /// </summary>
    public static string Deobfuscate(string normalized)
    {
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            sb.Append(c switch
            {
                '0' => 'o',
                '1' => 'i',
                '3' => 'e',
                '4' => 'a',
                '5' => 's',
                '7' => 't',
                '@' => 'a',
                '$' => 's',
                _ => c,
            });
        }

        return SpacedLetters().Replace(sb.ToString(), m => m.Value.Replace(".", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal));
    }

    [GeneratedRegex(@"[\u200B-\u200D\uFEFF\u00AD]")]
    private static partial Regex ZeroWidth();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    // Three or more single letters separated by one separator character.
    [GeneratedRegex(@"\b(?:[a-z][.\-_ ]){2,}[a-z]\b")]
    private static partial Regex SpacedLetters();
}

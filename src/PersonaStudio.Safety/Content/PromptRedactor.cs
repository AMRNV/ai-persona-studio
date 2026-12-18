using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PersonaStudio.Safety.Detection;

namespace PersonaStudio.Safety.Content;

/// <summary>
/// Blocked prompts are never stored in full (PRD §13.3): only a hash, the matching rule and a short
/// redacted excerpt, with the matched terms replaced by their category and digits masked.
/// </summary>
public static partial class PromptRedactor
{
    private const int Window = 24;

    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static string Excerpt(string text, IReadOnlyList<BannedMatch> matches)
    {
        var normalized = TextNormalizer.Normalize(text);
        var firstHit = -1;

        foreach (var match in matches)
        {
            var pattern = new Regex($@"(?<![a-z0-9]){Regex.Escape(match.Term)}(?![a-z0-9])", RegexOptions.CultureInvariant);
            var marker = $"[{match.Category}]";
            var m = pattern.Match(normalized);
            if (m.Success && (firstHit < 0 || m.Index < firstHit))
            {
                firstHit = m.Index;
            }

            normalized = pattern.Replace(normalized, marker);
        }

        normalized = Digits().Replace(normalized, "#");

        if (firstHit < 0)
        {
            return $"[{string.Join(", ", matches.Select(m => m.Category).Distinct())}]";
        }

        var start = Math.Max(0, firstHit - Window);
        var length = Math.Min(normalized.Length - start, (Window * 2) + 20);
        return string.Concat("…", normalized.AsSpan(start, length), "…");
    }

    [GeneratedRegex(@"\d")]
    private static partial Regex Digits();
}

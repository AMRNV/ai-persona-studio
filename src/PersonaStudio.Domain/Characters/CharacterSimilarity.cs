namespace PersonaStudio.Domain.Characters;

public sealed record SimilarityResult(Guid OtherCharacterId, string OtherName, double Overlap, IReadOnlyList<string> SharedTraits)
{
    public bool TooSimilar => Overlap >= CharacterSimilarity.WarningThreshold;
}

/// <summary>
/// Anti-cookie-cutter check (PRD §6.11): how much a character overlaps with another across archetype
/// dimensions, persona mode and niches. The wizard warns above <see cref="WarningThreshold"/>.
/// </summary>
public static class CharacterSimilarity
{
    public const double WarningThreshold = 0.7;

    public static SimilarityResult Compare(Character candidate, Character other)
    {
        var shared = new List<string>();
        double matches = 0;
        double axes = 0;

        foreach (var name in candidate.Dimensions.Keys.Union(other.Dimensions.Keys, StringComparer.OrdinalIgnoreCase))
        {
            axes++;
            if (candidate.Dimensions.TryGetValue(name, out var a)
                && other.Dimensions.TryGetValue(name, out var b)
                && string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            {
                matches++;
                shared.Add($"{name}: {a}");
            }
        }

        axes++;
        if (candidate.PersonaMode == other.PersonaMode)
        {
            matches++;
            shared.Add($"Persona: {candidate.PersonaMode}");
        }

        var nichesA = candidate.Niches.Select(n => n.NicheId).ToHashSet();
        var nichesB = other.Niches.Select(n => n.NicheId).ToHashSet();
        if (nichesA.Count > 0 || nichesB.Count > 0)
        {
            // Niches count as one axis, scored by Jaccard overlap.
            axes++;
            var jaccard = (double)nichesA.Intersect(nichesB).Count() / nichesA.Union(nichesB).Count();
            matches += jaccard;
            if (jaccard > 0)
            {
                shared.Add($"Niches: {jaccard:P0} shared");
            }
        }

        return new SimilarityResult(other.Id, other.DisplayName, Math.Round(matches / axes, 2), shared);
    }

    /// <summary>All others, most similar first.</summary>
    public static IReadOnlyList<SimilarityResult> CompareWithAll(Character candidate, IEnumerable<Character> others) =>
        [.. others.Where(o => o.Id != candidate.Id).Select(o => Compare(candidate, o)).OrderByDescending(r => r.Overlap)];
}

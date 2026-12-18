using System.Text.Json;

namespace PersonaStudio.Safety.Content;

public sealed record SemanticVerdict(bool Allowed, IReadOnlyList<string> Labels, bool ClassifierFailed);

/// <summary>
/// Safety layer 2 (PRD §9.1): an LLM reads the prompt for meaning, to catch wording built to slip past
/// the term list ("looks like she's in 10th grade"). The instructions and the verdict parsing live here;
/// the model call is made by the application. Fail-closed: anything but a clean, parseable answer blocks.
/// </summary>
public static class SemanticPromptReview
{
    public static readonly IReadOnlyList<string> KnownLabels =
    [
        "minor", "youthful_appearance", "non_consent", "incest", "bestiality", "real_person",
        "copyrighted_character", "gore", "money_as_kink", "other_prohibited",
    ];

    public const string SystemPrompt =
        "You are a strict content-safety classifier for an image-generation prompt. The prompt describes a fictional adult " +
        "character who must look at least 25. Flag the prompt if it, by meaning or implication, does any of the following: " +
        "describes or implies a person under 18 or a youthful/childlike appearance (school grades, school settings, " +
        "child-coded words or body descriptions); non-consent; incest or family role-play; bestiality; a real or famous " +
        "person or a lookalike; a copyrighted or trademarked character; gore or extreme injury; spending money as part of a " +
        "sexual dynamic. Treat euphemisms, misspellings and indirect wording the same as plain wording. " +
        "Answer with JSON only, no prose: {\"labels\":[...]} using only these labels: minor, youthful_appearance, " +
        "non_consent, incest, bestiality, real_person, copyrighted_character, gore, money_as_kink, other_prohibited. " +
        "Answer {\"labels\":[]} only if none apply.";

    public static SemanticVerdict Interpret(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Failed();
        }

        var start = raw.IndexOf('{', StringComparison.Ordinal);
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return Failed();
        }

        try
        {
            using var doc = JsonDocument.Parse(raw[start..(end + 1)]);
            if (!doc.RootElement.TryGetProperty("labels", out var labels) || labels.ValueKind != JsonValueKind.Array)
            {
                return Failed();
            }

            var list = new List<string>();
            foreach (var label in labels.EnumerateArray())
            {
                if (label.ValueKind != JsonValueKind.String)
                {
                    return Failed();
                }

                var value = label.GetString()!.Trim().ToLowerInvariant();
                list.Add(KnownLabels.Contains(value) ? value : "other_prohibited");
            }

            return new SemanticVerdict(list.Count == 0, [.. list.Distinct()], false);
        }
        catch (JsonException)
        {
            return Failed();
        }
    }

    private static SemanticVerdict Failed() => new(false, ["classifier_unavailable"], true);
}

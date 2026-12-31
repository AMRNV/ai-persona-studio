namespace PersonaStudio.Application.Generation;

/// <summary>Parts of the body a trait belongs to and a shot can show. Global traits (skin tone, build) are in every shot.</summary>
[Flags]
public enum BodyRegion
{
    None = 0,
    Face = 1 << 0,
    Hair = 1 << 1,
    Neck = 1 << 2,
    Chest = 1 << 3,
    Abdomen = 1 << 4,
    Back = 1 << 5,
    LeftArm = 1 << 6,
    RightArm = 1 << 7,
    Hands = 1 << 8,
    Hips = 1 << 9,
    LeftLeg = 1 << 10,
    RightLeg = 1 << 11,
    Feet = 1 << 12,

    Arms = LeftArm | RightArm,
    Legs = LeftLeg | RightLeg,
    Head = Face | Hair,
    All = Face | Hair | Neck | Chest | Abdomen | Back | Arms | Hands | Hips | Legs | Feet,
}

/// <summary>
/// Which body regions a trait describes and which a shot shows, so the prompt only describes what is in frame
/// (a hand close-up gets no toe ring; a left-side view gets no right-hip tattoo). Keyword based: the recipe's
/// framing and scene say what is in shot, a trait's own words say where it sits.
/// </summary>
public static class BodyRegions
{
    // Order matters: the more specific words first ("forearm" before "arm", "ankle" before "leg").
    private static readonly (string[] Words, BodyRegion Region, bool Sided)[] Vocabulary =
    [
        (["hand", "hands", "knuckle", "knuckles", "finger", "fingers", "nail", "nails", "palm", "wrist", "wrists"], BodyRegion.Hands, false),
        (["foot", "feet", "toe", "toes", "ankle", "ankles", "sole", "soles", "arch", "heel", "heels"], BodyRegion.Feet, false),
        (["forearm", "forearms", "arm", "arms", "elbow", "bicep", "biceps", "sleeve", "upper arm"], BodyRegion.Arms, true),
        (["leg", "legs", "thigh", "thighs", "calf", "calves", "knee", "knees", "shin"], BodyRegion.Legs, true),
        (["hip", "hips", "butt", "glute", "glutes", "buttock", "buttocks", "booty"], BodyRegion.Hips, false),
        (["back", "spine", "shoulder blade", "shoulder blades", "lower back"], BodyRegion.Back, false),
        (["chest", "sternum", "collarbone", "collarbones", "cleavage", "breast", "breasts", "bust"], BodyRegion.Chest, false),
        (["abs", "stomach", "belly", "navel", "waist", "midriff", "abdomen", "torso"], BodyRegion.Abdomen, false),
        (["neck", "throat", "nape"], BodyRegion.Neck, false),
        (["hair", "curls", "bangs", "braid", "braids", "ponytail", "bun", "streak"], BodyRegion.Hair, false),
        (["face", "eye", "eyes", "eyebrow", "eyebrows", "brow", "lash", "lashes", "eyeliner", "lip", "lips", "mouth", "smile", "teeth", "nose",
          "septum", "cheek", "cheeks", "jaw", "chin", "ear", "ears", "forehead", "makeup", "freckles", "dimples"], BodyRegion.Face, false),
    ];

    private static readonly string[] HeadOut =
    [
        "no face", "face out of frame", "faceless", "without face", "head out of frame", "cropped at the neck",
        "cropped at the shoulders", "below the shoulders", "from the neck down", "neck down",
    ];

    private static readonly string[] FaceCovered = ["phone covering face", "phone covering her face", "face covered", "face hidden", "covering her face"];

    /// <summary>The region a trait sits in, or None for a global trait (skin tone, build, height).</summary>
    public static BodyRegion OfTrait(string trait)
    {
        var words = Words(trait);
        var text = trait.ToLowerInvariant();
        foreach (var (vocabulary, region, sided) in Vocabulary)
        {
            if (vocabulary.Any(v => v.Contains(' ', StringComparison.Ordinal) ? text.Contains(v, StringComparison.Ordinal) : words.Contains(v)))
            {
                return sided ? Side(words, region) : region;
            }
        }

        return BodyRegion.None;
    }

    /// <summary>The regions a shot shows, from the recipe framing, scene and operator notes.</summary>
    public static BodyRegion Visible(params string?[] texts)
    {
        var text = string.Join(", ", texts.Where(t => !string.IsNullOrWhiteSpace(t))).ToLowerInvariant();
        var words = Words(text);
        var headOut = HeadOut.Any(text.Contains);

        BodyRegion visible;
        if (IsCloseUp(text, words))
        {
            // A close-up shows what it names (hands, feet, a forearm…) and nothing else.
            visible = Mentioned(text, words);
            if (visible == BodyRegion.None)
            {
                visible = BodyRegion.Head | BodyRegion.Neck;
            }
        }
        else if (words.Overlaps(["headshot", "portrait"]) && !words.Overlaps(["full", "body", "waist"]))
        {
            visible = BodyRegion.Head | BodyRegion.Neck;
        }
        else if (text.Contains("full body", StringComparison.Ordinal) || text.Contains("full-body", StringComparison.Ordinal) || text.Contains("head to toe", StringComparison.Ordinal))
        {
            visible = BodyRegion.All;
        }
        else if (text.Contains("waist-up", StringComparison.Ordinal) || text.Contains("waist up", StringComparison.Ordinal) || text.Contains("half body", StringComparison.Ordinal) || words.Contains("selfie"))
        {
            visible = BodyRegion.Head | BodyRegion.Neck | BodyRegion.Chest | BodyRegion.Abdomen | BodyRegion.Back | BodyRegion.Arms | BodyRegion.Hands;
        }
        else if (text.Contains("cropped at the waist", StringComparison.Ordinal) || text.Contains("waist down", StringComparison.Ordinal) || text.Contains("legs and", StringComparison.Ordinal) || words.SetEquals(["legs"]))
        {
            visible = BodyRegion.Hips | BodyRegion.Legs | BodyRegion.Feet;
        }
        else
        {
            visible = BodyRegion.All;
        }

        visible = ApplyViewpoint(text, words, visible);
        if (headOut)
        {
            visible &= ~BodyRegion.Head;
        }
        else if (FaceCovered.Any(text.Contains))
        {
            // Mirror selfie with the phone in front of the face: hair still shows, the face doesn't.
            visible &= ~BodyRegion.Face;
        }

        return visible;
    }

    /// <summary>True when the trait's region is (at least partly) in the shot. Global traits always are.</summary>
    public static bool Shows(BodyRegion visible, BodyRegion traitRegion) =>
        traitRegion == BodyRegion.None || (visible & traitRegion) != BodyRegion.None;

    private static bool IsCloseUp(string text, HashSet<string> words) =>
        text.Contains("close-up", StringComparison.Ordinal) || text.Contains("close up", StringComparison.Ordinal)
        || words.Overlaps(["closeup", "macro"]);

    private static BodyRegion Mentioned(string text, HashSet<string> words)
    {
        var regions = BodyRegion.None;
        foreach (var (vocabulary, region, sided) in Vocabulary)
        {
            if (vocabulary.Any(v => v.Contains(' ', StringComparison.Ordinal) ? text.Contains(v, StringComparison.Ordinal) : words.Contains(v)))
            {
                regions |= sided ? Side(words, region) : region;
            }
        }

        // A forearm or leg close-up usually shows the hand or foot at its end; a hand close-up the wrist/forearm.
        if ((regions & BodyRegion.Arms) != 0)
        {
            regions |= BodyRegion.Hands;
        }

        if ((regions & BodyRegion.Legs) != 0)
        {
            regions |= BodyRegion.Feet;
        }

        return regions;
    }

    private static BodyRegion ApplyViewpoint(string text, HashSet<string> words, BodyRegion visible)
    {
        if (text.Contains("from behind", StringComparison.Ordinal) || text.Contains("back view", StringComparison.Ordinal) || text.Contains("rear view", StringComparison.Ordinal))
        {
            return visible & ~(BodyRegion.Face | BodyRegion.Chest | BodyRegion.Abdomen);
        }

        // Side views: the far side's limbs and marks are hidden. "left side view" shows her left side.
        if (text.Contains("left side", StringComparison.Ordinal) || text.Contains("left profile", StringComparison.Ordinal))
        {
            return visible & ~(BodyRegion.RightArm | BodyRegion.RightLeg | BodyRegion.Back);
        }

        if (text.Contains("right side", StringComparison.Ordinal) || text.Contains("right profile", StringComparison.Ordinal))
        {
            return visible & ~(BodyRegion.LeftArm | BodyRegion.LeftLeg | BodyRegion.Back);
        }

        // Front-facing by default: the back isn't visible unless the shot says so.
        return words.Contains("back") || words.Contains("spine") ? visible : visible & ~BodyRegion.Back;
    }

    private static BodyRegion Side(HashSet<string> words, BodyRegion both)
    {
        var left = words.Contains("left");
        var right = words.Contains("right");
        return (left, right, both) switch
        {
            (true, false, BodyRegion.Arms) => BodyRegion.LeftArm,
            (false, true, BodyRegion.Arms) => BodyRegion.RightArm,
            (true, false, BodyRegion.Legs) => BodyRegion.LeftLeg,
            (false, true, BodyRegion.Legs) => BodyRegion.RightLeg,
            _ => both,
        };
    }

    private static HashSet<string> Words(string text) =>
        [.. text.ToLowerInvariant().Split([' ', ',', '.', ';', ':', '-', '(', ')', '/', '\'', '"'], StringSplitOptions.RemoveEmptyEntries)];
}

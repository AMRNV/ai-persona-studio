using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Library;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Safety.Content;

/// <summary>What the classifiers on the GPU worker reported for one image (PRD §7.5, §13.3).</summary>
public sealed record ImageInspection(
    ContentRating ClassifiedRating,
    bool RatingUncertain,
    bool FaceDetected,
    IReadOnlyList<double> FaceAgeEstimates,
    int Width,
    int Height,
    bool LooksBlank);

/// <param name="TargetRating">Rating the item was planned at.</param>
/// <param name="Platform">Target platform, or null for internal reference sheets.</param>
/// <param name="FaceMustBeHidden">A hard visibility rule hides the face.</param>
/// <param name="FaceShownAllowed">A soft face rule was relaxed for this item (or no face rule exists).</param>
public sealed record ImageQcContext(ContentRating TargetRating, Platform? Platform, bool FaceMustBeHidden, bool FaceShownAllowed);

public sealed record ImageGateResult(bool Blocked, bool MisroutedToSfwStore, bool ReratedNsfw, IReadOnlyList<string> Flags);

/// <summary>Stable QC flag codes.</summary>
public static class ImageFlags
{
    public const string FaceUnder25 = "face-age-under-25";
    public const string FaceAgeUnavailable = "face-age-unavailable";
    public const string NsfwInSfwStore = "nsfw-in-sfw-store";
    public const string ReratedNsfw = "rerated-nsfw";
    public const string FaceVisibleHardRule = "face-visible-hard-rule";
    public const string FaceVisibleSoftRule = "face-visible-soft-rule";
    public const string Defect = "defect";
}

/// <summary>
/// Safety layer 3 (PRD §9.1): output checks before anything reaches the approval queue. Deterministic over
/// the classifier outputs and fail-closed: a face without an age estimate is blocked; an uncertain rating
/// counts as NSFW.
/// </summary>
public sealed class ImageSafetyGate
{
    private readonly TimeProvider _time;

    internal ImageSafetyGate(TimeProvider time) => _time = time;

    public ImageGateResult Inspect(GeneratedImage image, ImageInspection inspection, ImageQcContext ctx)
    {
        var now = _time.GetUtcNow();
        var misrouted = false;
        var rerated = false;

        // Fail-safe rating: unsure is NSFW. NSFW bytes found in the SFW store are blocked and deleted.
        if (inspection.ClassifiedRating == ContentRating.Nsfw || inspection.RatingUncertain)
        {
            image.RateNsfw();
            if (!image.StoredInNsfwStore)
            {
                image.Block(ImageFlags.NsfwInSfwStore, now);
                misrouted = true;
            }

            if (ctx.TargetRating == ContentRating.Sfw)
            {
                image.Flag(ImageFlags.ReratedNsfw);
                rerated = true;
            }
        }

        if (inspection.FaceDetected && inspection.FaceAgeEstimates.Count == 0)
        {
            image.Block(ImageFlags.FaceAgeUnavailable, now);
        }

        if (inspection.FaceAgeEstimates.Any(age => age < SafetyLimits.MinimumEstimatedFaceAge))
        {
            image.Block(ImageFlags.FaceUnder25, now);
        }

        if (inspection.FaceDetected && ctx.FaceMustBeHidden)
        {
            image.AutoReject(ImageFlags.FaceVisibleHardRule, now);
        }
        else if (inspection.FaceDetected && !ctx.FaceShownAllowed)
        {
            image.Flag(ImageFlags.FaceVisibleSoftRule);
        }

        if (inspection.LooksBlank || Math.Min(inspection.Width, inspection.Height) < SafetyLimits.MinimumImageSidePixels)
        {
            image.AutoReject(ImageFlags.Defect, now);
        }

        return new ImageGateResult(image.Decision == ImageDecision.Blocked, misrouted, rerated, [.. image.QcFlags]);
    }
}

using Microsoft.EntityFrameworkCore;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Content;
using PersonaStudio.Domain.Models;
using PersonaStudio.Domain.Niches;

namespace PersonaStudio.Infrastructure.Persistence;

/// <summary>
/// Seeds structural catalog data once: the archetype dimensions of PRD §6.11 and the reference-sheet
/// recipe. In mock (demo) mode it also registers a demo base model and an SFW demo recipe, so the whole
/// pipeline can be tried without a GPU. No character data is ever seeded (PRD §15).
/// </summary>
public static class CatalogSeeder
{
    public const string DefaultWorkflow = "sdxl-character-v1";

    public static async Task SeedAsync(PersonaStudioDbContext db, bool demoMode, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!await db.ArchetypeDimensions.AnyAsync(cancellationToken))
        {
            db.ArchetypeDimensions.AddRange(
                ArchetypeDimension.Create("Age band", "Look age. Base models skew young: 30s and up need age-consistent LoRAs.", ["25-29", "30s", "40s", "50s", "60+"]),
                ArchetypeDimension.Create("Body type", "Overall build (always adult).", ["athletic", "muscular", "slim", "curvy", "plus-size", "very tall", "short"]),
                ArchetypeDimension.Create("Enhancements", "Fixed or storyline modifications (appearance versions).", ["none", "breast augmentation", "lip filler", "heavy tattoos", "many piercings", "stretched lobes"]),
                ArchetypeDimension.Create("Focus", "What is shown.", ["full body", "face-forward", "feet-only", "legs", "hands", "voice/text-heavy"]),
                ArchetypeDimension.Create("Aesthetic", "Visual style (original designs only).", ["sporty", "alt/goth", "girl-next-door", "glam", "cottagecore", "corporate", "fantasy"]));
        }

        if (!await db.Recipes.AnyAsync(r => r.ContentType == ContentType.ReferenceSheet, cancellationToken))
        {
            db.Recipes.Add(Recipe.Create(
                "ReferenceSheet",
                ContentType.ReferenceSheet,
                "character reference sheet, neutral grey studio background, even soft lighting, plain fitted clothing, front view, side view, three-quarter view, full body view",
                null,
                "full body, centred, sharp focus",
                [],
                [],
                6,
                Explicitness.SfwOnly,
                [],
                DefaultWorkflow));
        }

        if (demoMode)
        {
            if (!await db.ModelAssets.AnyAsync(cancellationToken))
            {
                db.ModelAssets.Add(ModelAsset.Register(
                    "sdxl-base-1.0",
                    ModelKind.BaseModel,
                    ModelStyle.Photoreal,
                    "CreativeML Open RAIL++-M",
                    new Uri("https://github.com/Stability-AI/generative-models/blob/main/model_licenses/LICENSE-SDXL1.0"),
                    commercialUseAllowed: true,
                    characterId: null,
                    "Demo-mode entry. Check Attachment A use restrictions before production use (ADR-0005).",
                    time.GetUtcNow()));
            }

            if (!await db.Recipes.AnyAsync(r => r.Name == "MorningCoffeeCasual", cancellationToken))
            {
                db.Recipes.Add(Recipe.Create(
                    "MorningCoffeeCasual",
                    ContentType.FeedPost,
                    "candid morning photo holding a mug of coffee, natural window light, relaxed smile",
                    null,
                    "waist-up, vertical 4:5",
                    ["casual"],
                    ["home"],
                    1,
                    Explicitness.SfwOnly,
                    [Platform.Fanvue, Platform.Instagram],
                    DefaultWorkflow));
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}

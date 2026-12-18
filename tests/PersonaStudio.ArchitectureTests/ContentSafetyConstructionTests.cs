using System.Reflection;
using PersonaStudio.Domain.Library;
using PersonaStudio.Domain.Niches;
using PersonaStudio.Safety.Content;

namespace PersonaStudio.ArchitectureTests;

/// <summary>
/// ADR-0008 and ADR-0010: only the Safety assembly can block an image, rate it NSFW or approve a niche,
/// and reference images only come from approved engine output or an attested synthetic upload.
/// </summary>
public class ContentSafetyConstructionTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Theory]
    [InlineData(typeof(GeneratedImage), "Block")]
    [InlineData(typeof(GeneratedImage), "Flag")]
    [InlineData(typeof(GeneratedImage), "AutoReject")]
    [InlineData(typeof(GeneratedImage), "RateNsfw")]
    [InlineData(typeof(Niche), "MarkApproved")]
    [InlineData(typeof(Niche), "MarkRejected")]
    public void Safety_only_decisions_are_not_public(Type type, string method)
    {
        var found = type.GetMethod(method, Instance);
        Assert.NotNull(found);
        Assert.True(found!.IsAssembly, $"{type.Name}.{method} must be internal.");
    }

    [Fact]
    public void Safety_only_state_has_no_public_setters()
    {
        string[] imageGuarded = [nameof(GeneratedImage.Decision), nameof(GeneratedImage.Rating), nameof(GeneratedImage.BlockReason), nameof(GeneratedImage.QcFlags)];
        foreach (var name in imageGuarded)
        {
            Assert.False(typeof(GeneratedImage).GetProperty(name)!.SetMethod?.IsPublic ?? false, $"GeneratedImage.{name}");
        }

        Assert.False(typeof(Niche).GetProperty(nameof(Niche.ReviewState))!.SetMethod?.IsPublic ?? false);
    }

    [Fact]
    public void Reference_images_have_no_public_constructor() =>
        Assert.Empty(typeof(ReferenceImage).GetConstructors());

    [Theory]
    [InlineData(typeof(NicheGate))]
    [InlineData(typeof(ImageSafetyGate))]
    public void Gates_are_only_built_by_the_policy_engine(Type gate) =>
        Assert.Empty(gate.GetConstructors());
}

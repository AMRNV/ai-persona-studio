using PersonaStudio.Domain.Common;

namespace PersonaStudio.Domain.Models;

public enum ModelKind
{
    BaseModel = 1,
    Lora = 2,
    IpAdapter = 3,
    Classifier = 4,
}

public enum ModelStyle
{
    Photoreal = 1,
    Stylised = 2,
}

/// <summary>
/// A registered model, LoRA or classifier with its licence (ADR-0005, PRD §9.2). The engine refuses to
/// generate with anything not registered or not licensed for commercial use.
/// </summary>
public sealed class ModelAsset : Entity
{
    private ModelAsset()
    {
    }

    /// <summary>Stable key used in workflows and appearance versions, e.g. "sdxl-base-1.0".</summary>
    public string Key { get; private set; } = string.Empty;

    public ModelKind Kind { get; private set; }

    public ModelStyle? Style { get; private set; }

    /// <summary>Licence name, e.g. "CreativeML Open RAIL++-M".</summary>
    public string Licence { get; private set; } = string.Empty;

    public Uri? LicenceUrl { get; private set; }

    public bool CommercialUseAllowed { get; private set; }

    /// <summary>For LoRAs: the character it was trained for.</summary>
    public Guid? CharacterId { get; private set; }

    public string Notes { get; private set; } = string.Empty;

    public DateTimeOffset RegisteredAt { get; private set; }

    public static ModelAsset Register(string key, ModelKind kind, ModelStyle? style, string licence, Uri? licenceUrl, bool commercialUseAllowed, Guid? characterId, string notes, DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsWhiteSpace))
        {
            throw new DomainRuleException("A model key is required and has no spaces.");
        }

        if (string.IsNullOrWhiteSpace(licence))
        {
            throw new DomainRuleException("Every model records its licence (ADR-0005).");
        }

        return new ModelAsset
        {
            Key = key.Trim(),
            Kind = kind,
            Style = style,
            Licence = licence.Trim(),
            LicenceUrl = licenceUrl,
            CommercialUseAllowed = commercialUseAllowed,
            CharacterId = characterId,
            Notes = notes.Trim(),
            RegisteredAt = at,
        };
    }
}

public static class ModelLicencePolicy
{
    /// <summary>
    /// Problems with the models a generation would use: unregistered keys, wrong kinds, or licences that
    /// don't allow commercial use. Empty means OK.
    /// </summary>
    public static IReadOnlyList<string> Check(string? baseModelKey, IReadOnlyCollection<string> loraKeys, IReadOnlyCollection<ModelAsset> registry)
    {
        var problems = new List<string>();
        var byKey = registry.ToDictionary(m => m.Key, StringComparer.OrdinalIgnoreCase);

        void CheckOne(string key, ModelKind expected)
        {
            if (!byKey.TryGetValue(key, out var model))
            {
                problems.Add($"Model \"{key}\" isn't registered.");
            }
            else if (model.Kind != expected)
            {
                problems.Add($"\"{key}\" is a {model.Kind}, not a {expected}.");
            }
            else if (!model.CommercialUseAllowed)
            {
                problems.Add($"\"{key}\" ({model.Licence}) isn't licensed for commercial use.");
            }
        }

        if (string.IsNullOrWhiteSpace(baseModelKey))
        {
            problems.Add("The appearance version has no base model.");
        }
        else
        {
            CheckOne(baseModelKey, ModelKind.BaseModel);
        }

        foreach (var lora in loraKeys)
        {
            CheckOne(lora, ModelKind.Lora);
        }

        return problems;
    }
}

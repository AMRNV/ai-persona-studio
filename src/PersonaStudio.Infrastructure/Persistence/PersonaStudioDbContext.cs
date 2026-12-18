using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using PersonaStudio.Domain.Audit;
using PersonaStudio.Domain.Canon;
using PersonaStudio.Domain.Characters;
using PersonaStudio.Domain.Content;
using PersonaStudio.Domain.Fans;
using PersonaStudio.Domain.Library;
using PersonaStudio.Domain.Models;
using PersonaStudio.Domain.Niches;
using PersonaStudio.Domain.Money;
using PersonaStudio.Domain.Operations;

namespace PersonaStudio.Infrastructure.Persistence;

/// <summary>The single operator account (ADR-0009). Public registration is disabled.</summary>
public sealed class ApplicationUser : IdentityUser
{
}

public sealed class PersonaStudioDbContext(DbContextOptions<PersonaStudioDbContext> options)
    : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<Character> Characters => Set<Character>();

    public DbSet<AppearanceVersion> AppearanceVersions => Set<AppearanceVersion>();

    public DbSet<TraitTrack> TraitTracks => Set<TraitTrack>();

    public DbSet<VisibilityRule> VisibilityRules => Set<VisibilityRule>();

    public DbSet<ContentItem> ContentItems => Set<ContentItem>();

    public DbSet<Person> Persons => Set<Person>();

    public DbSet<Fan> Fans => Set<Fan>();

    public DbSet<Transaction> Transactions => Set<Transaction>();

    public DbSet<CanonFact> CanonFacts => Set<CanonFact>();

    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    public DbSet<KillSwitchState> KillSwitch => Set<KillSwitchState>();

    public DbSet<Niche> Niches => Set<Niche>();

    public DbSet<ArchetypeDimension> ArchetypeDimensions => Set<ArchetypeDimension>();

    public DbSet<WardrobeItem> WardrobeItems => Set<WardrobeItem>();

    public DbSet<Location> Locations => Set<Location>();

    public DbSet<Recipe> Recipes => Set<Recipe>();

    public DbSet<ModelAsset> ModelAssets => Set<ModelAsset>();

    public DbSet<ReferenceImage> ReferenceImages => Set<ReferenceImage>();

    public DbSet<GenerationRun> GenerationRuns => Set<GenerationRun>();

    public DbSet<GeneratedImage> GeneratedImages => Set<GeneratedImage>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Character>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.DisplayName).HasMaxLength(100);
            e.Property(x => x.TimeZoneId).HasMaxLength(64);
            e.Property(x => x.Personality).HasConversion(JsonConverter<Dictionary<string, int>>(), JsonComparer<Dictionary<string, int>>());
            e.Property(x => x.CustomAttributes).HasConversion(JsonConverter<Dictionary<string, string>>(), JsonComparer<Dictionary<string, string>>());
            e.Property(x => x.Dimensions).HasConversion(JsonConverter<Dictionary<string, string>>(), JsonComparer<Dictionary<string, string>>());
            e.Property(x => x.Voice).HasConversion(JsonConverter<VoiceProfile>(), JsonComparer<VoiceProfile>());
            e.Property(x => x.ShortBio).HasMaxLength(500);
            e.Property(x => x.Occupation).HasMaxLength(200);
            e.Property(x => x.HomeCity).HasMaxLength(200);
            e.HasMany(x => x.Niches).WithOne().HasForeignKey(x => x.CharacterId);
            e.Navigation(x => x.Niches).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.HasMany(x => x.AppearanceVersions).WithOne().HasForeignKey(x => x.CharacterId);
            e.HasMany(x => x.TraitTracks).WithOne().HasForeignKey(x => x.CharacterId);
            e.HasMany(x => x.VisibilityRules).WithOne().HasForeignKey(x => x.CharacterId);
            e.Navigation(x => x.AppearanceVersions).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Navigation(x => x.TraitTracks).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Navigation(x => x.VisibilityRules).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Ignore(x => x.CanPublishOrSell);
        });

        builder.Entity<AppearanceVersion>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.MutableTraitRules).HasConversion(JsonConverter<Dictionary<string, List<string>>>(), JsonComparer<Dictionary<string, List<string>>>());
            e.HasMany(x => x.BodyMarks).WithOne().HasForeignKey(x => x.AppearanceVersionId);
            e.Navigation(x => x.BodyMarks).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.HasIndex(x => new { x.CharacterId, x.EffectiveFrom }).IsUnique();
        });

        builder.Entity<BodyMark>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
        });

        builder.Entity<TraitTrack>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.BaseValue).HasPrecision(9, 2);
            e.Property(x => x.PromptBands).HasConversion(JsonConverter<List<TraitBand>>(), JsonComparer<List<TraitBand>>());
            e.HasMany(x => x.Phases).WithOne().HasForeignKey(x => x.TraitTrackId);
            e.Navigation(x => x.Phases).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        builder.Entity<TraitPhase>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.StartValue).HasPrecision(9, 2);
            e.Property(x => x.EndValue).HasPrecision(9, 2);
        });

        builder.Entity<VisibilityRule>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
        });

        builder.Entity<ContentItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.PriceCad).HasPrecision(9, 2);
            e.Property(x => x.RecipeName).HasMaxLength(100);
            e.OwnsOne(x => x.CaptionRef);
            e.HasIndex(x => new { x.CharacterId, x.State });
            e.HasIndex(x => new { x.State, x.GenerationRequestedAt });
        });

        builder.Entity<Niche>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => x.Name).IsUnique();
            e.OwnsOne(x => x.SensitiveVocabulary);
            e.Ignore(x => x.IsUsable);
        });

        builder.Entity<CharacterNiche>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasOne<Niche>().WithMany().HasForeignKey(x => x.NicheId);
            e.HasIndex(x => new { x.CharacterId, x.NicheId }).IsUnique();
        });

        builder.Entity<ArchetypeDimension>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => x.Name).IsUnique();
        });

        builder.Entity<WardrobeItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasOne<Character>().WithMany().HasForeignKey(x => x.CharacterId);
        });

        builder.Entity<Location>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasOne<Character>().WithMany().HasForeignKey(x => x.CharacterId);
        });

        builder.Entity<Recipe>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.WorkflowName).HasMaxLength(100);
            e.HasIndex(x => x.Name).IsUnique();
            e.OwnsOne(x => x.SensitiveTemplate);
            e.Ignore(x => x.Rating);
        });

        builder.Entity<ModelAsset>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Licence).HasMaxLength(200);
            e.HasIndex(x => x.Key).IsUnique();
        });

        builder.Entity<ReferenceImage>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Label).HasMaxLength(100);
            e.Property(x => x.StorageKey).HasMaxLength(300);
            e.HasIndex(x => x.CharacterId);
        });

        builder.Entity<GenerationRun>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Provider).HasMaxLength(50);
            e.Property(x => x.JobId).HasMaxLength(200);
            e.Property(x => x.BaseModelKey).HasMaxLength(100);
            e.Property(x => x.WorkflowName).HasMaxLength(100);
            e.Property(x => x.VisibilityDecisions).HasConversion(JsonConverter<Dictionary<string, bool>>(), JsonComparer<Dictionary<string, bool>>());
            e.OwnsOne(x => x.PromptRef);
            e.HasIndex(x => new { x.Status, x.SubmittedAt });
            e.HasIndex(x => x.ContentItemId);
        });

        builder.Entity<GeneratedImage>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.StorageKey).HasMaxLength(300);
            e.Ignore(x => x.IsInLibrary);
            e.HasIndex(x => x.ContentItemId);
            e.HasIndex(x => new { x.CharacterId, x.Decision });
        });

        builder.Entity<Person>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.SelfLimitCad).HasPrecision(9, 2);
            e.Ignore(x => x.IsSellingBlocked);
        });

        builder.Entity<Fan>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.PlatformUserId).HasMaxLength(128);
            e.HasIndex(x => new { x.Platform, x.PlatformUserId }).IsUnique();
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId);
        });

        builder.Entity<Transaction>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.AmountOriginal).HasPrecision(12, 2);
            e.Property(x => x.FxRateToCad).HasPrecision(12, 6);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Ignore(x => x.AmountCad);
            e.Ignore(x => x.CountsTowardFanSpend);
            e.HasIndex(x => new { x.PersonId, x.OccurredAt });
        });

        builder.Entity<CanonFact>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.OwnsOne(x => x.SensitiveText);
        });

        builder.Entity<AuditEvent>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Action).HasMaxLength(100);
            e.Property(x => x.Actor).HasMaxLength(100);
            e.HasIndex(x => x.OccurredAt);
        });

        builder.Entity<KillSwitchState>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
        });
    }

    private static ValueConverter<T, string> JsonConverter<T>()
        where T : new() =>
        new(
            v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
            v => JsonSerializer.Deserialize<T>(v, JsonSerializerOptions.Default) ?? new T());

    private static ValueComparer<T> JsonComparer<T>()
        where T : new() =>
        new(
            (a, b) => JsonSerializer.Serialize(a, JsonSerializerOptions.Default) == JsonSerializer.Serialize(b, JsonSerializerOptions.Default),
            v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default).GetHashCode(StringComparison.Ordinal),
            v => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, JsonSerializerOptions.Default), JsonSerializerOptions.Default) ?? new T());
}

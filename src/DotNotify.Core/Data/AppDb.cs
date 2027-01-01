using System.Text.Json;
using DotNotify.Sdk;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DotNotify.Core.Data;

public sealed class AppDb(DbContextOptions<AppDb> options) : DbContext(options)
{
    public static readonly MySqlServerVersion ServerVersion = new(new Version(8, 4, 0));

    public DbSet<Guild> Guilds => Set<Guild>();
    public DbSet<GuildDisabledItem> DisabledItems => Set<GuildDisabledItem>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<StoredRoadReport> Reports => Set<StoredRoadReport>();
    public DbSet<SourceState> Sources => Set<SourceState>();
    public DbSet<Change> Changes => Set<Change>();
    public DbSet<Delivery> Deliveries => Set<Delivery>();
    public DbSet<PluginRecord> Plugins => Set<PluginRecord>();
    public DbSet<PluginSettingValue> PluginSettings => Set<PluginSettingValue>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<UserGuild> UserGuilds => Set<UserGuild>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<Enum>().HaveConversion<string>().HaveMaxLength(20);
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        // Source and report IDs come from plugins and are case sensitive.
        m.UseCollation("utf8mb4_bin");

        m.Entity<Guild>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(100);
        });
        m.Entity<GuildDisabledItem>(e =>
        {
            e.HasKey(x => new { x.GuildId, x.Type, x.Key });
            e.Property(x => x.Key).HasMaxLength(64);
        });
        m.Entity<Subscription>(e =>
        {
            e.HasIndex(x => x.GuildId);
            e.HasIndex(x => x.SourceId);
            e.Property(x => x.SourceId).HasMaxLength(32);
            e.Property(x => x.Road).HasMaxLength(50);
            e.Property(x => x.PauseReason).HasMaxLength(300);
            Json(e.Property(x => x.ReportIds));
        });
        m.Entity<StoredRoadReport>(e =>
        {
            e.HasKey(x => new { x.SourceId, x.ReportId });
            e.Property(x => x.SourceId).HasMaxLength(32);
            e.Property(x => x.ReportId).HasMaxLength(64);
            Json(e.Property(x => x.Report));
        });
        m.Entity<SourceState>(e =>
        {
            e.HasKey(x => x.SourceId);
            e.Property(x => x.SourceId).HasMaxLength(32);
            e.Property(x => x.LastError).HasMaxLength(500);
        });
        m.Entity<Change>(e =>
        {
            e.HasIndex(x => x.At);
            e.Property(x => x.SourceId).HasMaxLength(32);
            e.Property(x => x.ReportId).HasMaxLength(64);
            Json(e.Property(x => x.Old));
            Json(e.Property(x => x.New));
        });
        m.Entity<Delivery>(e =>
        {
            e.HasIndex(x => new { x.SubscriptionId, x.ChangeId }).IsUnique();
            e.HasIndex(x => new { x.State, x.NextAttempt });
            e.HasIndex(x => new { x.SubscriptionId, x.ReportId });
            e.HasIndex(x => x.GuildId);
            e.Property(x => x.ReportId).HasMaxLength(64);
            e.Property(x => x.Error).HasMaxLength(500);
        });
        m.Entity<PluginRecord>(e =>
        {
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.Folder).HasMaxLength(200);
            e.Property(x => x.StagedFolder).HasMaxLength(200);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.StagedSha256).HasMaxLength(64);
            e.Property(x => x.StagedName).HasMaxLength(100);
            e.Property(x => x.StagedVersion).HasMaxLength(50);
        });
        m.Entity<PluginSettingValue>(e =>
        {
            e.HasKey(x => new { x.PluginId, x.Key });
            e.Property(x => x.PluginId).HasMaxLength(64);
            e.Property(x => x.Key).HasMaxLength(64);
        });
        m.Entity<AuditEntry>(e =>
        {
            e.HasIndex(x => x.At);
            e.Property(x => x.UserName).HasMaxLength(100);
            e.Property(x => x.Action).HasMaxLength(500);
        });
        m.Entity<UserGuild>(e =>
        {
            e.HasKey(x => new { x.UserId, x.GuildId });
            e.Property(x => x.Name).HasMaxLength(100);
        });
    }

    static void Json<T>(PropertyBuilder<T> property) => property.HasColumnType("longtext").HasConversion(
        v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
        v => JsonSerializer.Deserialize<T>(v, JsonSerializerOptions.Default)!,
        new ValueComparer<T>(
            (a, b) => JsonSerializer.Serialize(a, JsonSerializerOptions.Default) == JsonSerializer.Serialize(b, JsonSerializerOptions.Default),
            v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default).GetHashCode(),
            v => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, JsonSerializerOptions.Default), JsonSerializerOptions.Default)!));
}

/// <summary>Lets "dotnet ef migrations add" run without a database or settings.</summary>
public sealed class AppDbDesignFactory : IDesignTimeDbContextFactory<AppDb>
{
    public AppDb CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<AppDb>()
        .UseMySql("Server=localhost;Database=design", AppDb.ServerVersion).Options);
}

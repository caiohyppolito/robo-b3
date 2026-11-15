using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using RoboB3.Domain.Paper;

namespace RoboB3.Infrastructure.Persistence.Configurations;

internal static class JsonColumn
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Linhas gravadas antes destas colunas existirem vieram com texto vazio: valem como coleção vazia.
    private static Dictionary<string, decimal> ReadDictionary(string v) =>
        string.IsNullOrWhiteSpace(v) ? [] : JsonSerializer.Deserialize<Dictionary<string, decimal>>(v, Json) ?? [];

    private static List<float> ReadList(string v) =>
        string.IsNullOrWhiteSpace(v) ? [] : JsonSerializer.Deserialize<List<float>>(v, Json) ?? [];

    public static PropertyBuilder<IReadOnlyDictionary<string, decimal>> AsJson(this PropertyBuilder<IReadOnlyDictionary<string, decimal>> property) =>
        property.HasConversion(
            new ValueConverter<IReadOnlyDictionary<string, decimal>, string>(
                v => JsonSerializer.Serialize(v, Json),
                v => ReadDictionary(v)),
            new ValueComparer<IReadOnlyDictionary<string, decimal>>(
                (a, b) => JsonSerializer.Serialize(a, Json) == JsonSerializer.Serialize(b, Json),
                v => JsonSerializer.Serialize(v, Json).GetHashCode(StringComparison.Ordinal),
                v => new Dictionary<string, decimal>(v)));

    public static PropertyBuilder<IReadOnlyList<float>> AsJson(this PropertyBuilder<IReadOnlyList<float>> property) =>
        property.HasConversion(
            new ValueConverter<IReadOnlyList<float>, string>(
                v => JsonSerializer.Serialize(v, Json),
                v => ReadList(v)),
            new ValueComparer<IReadOnlyList<float>>(
                (a, b) => a!.SequenceEqual(b!),
                v => v.Aggregate(0, (h, f) => HashCode.Combine(h, f)),
                v => v.ToList()));
}

internal sealed class StrategyAssignmentConfiguration : IEntityTypeConfiguration<StrategyAssignment>
{
    public void Configure(EntityTypeBuilder<StrategyAssignment> builder)
    {
        builder.ToTable("StrategyAssignments");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Symbol).HasMaxLength(20);
        builder.Property(a => a.StrategyKey).HasMaxLength(50);
        builder.Property(a => a.Timeframe).HasConversion<string>().HasMaxLength(5);
        builder.Property(a => a.Parameters).AsJson();
        builder.Property(a => a.ArmedDirection).HasConversion<string>().HasMaxLength(10);
        builder.Property(a => a.ArmedLevel).HasPrecision(18, 4);
        builder.Property(a => a.ArmedStop).HasPrecision(18, 4);
        builder.Property(a => a.ArmedTarget).HasPrecision(18, 4);
        builder.HasOne<Domain.MarketData.Asset>().WithMany().HasForeignKey(a => a.Symbol).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PaperAccountConfiguration : IEntityTypeConfiguration<PaperAccount>
{
    public void Configure(EntityTypeBuilder<PaperAccount> builder)
    {
        builder.ToTable("PaperAccount");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Ignore(a => a.Mode);
        foreach (var name in new[]
        {
            nameof(PaperAccount.InitialCapital), nameof(PaperAccount.Cash), nameof(PaperAccount.PeakEquity),
            nameof(PaperAccount.DayStartEquity), nameof(PaperAccount.CostsPaid), nameof(PaperAccount.RealizedProfit),
        })
        {
            builder.Property(name).HasPrecision(18, 4);
        }
    }
}

internal sealed class PaperPositionConfiguration : IEntityTypeConfiguration<PaperPosition>
{
    public void Configure(EntityTypeBuilder<PaperPosition> builder)
    {
        builder.ToTable("PaperPositions");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Symbol).HasMaxLength(20);
        builder.Property(p => p.ContractSymbol).HasMaxLength(30);
        builder.Property(p => p.StrategyKey).HasMaxLength(50);
        builder.Property(p => p.Direction).HasConversion<string>().HasMaxLength(10);
        builder.Property(p => p.Mode).HasConversion<string>().HasMaxLength(10).HasDefaultValue(Domain.Execution.ExecutionMode.Paper);
        builder.HasIndex(p => p.Mode);
        foreach (var name in new[]
        {
            nameof(PaperPosition.EntryPrice), nameof(PaperPosition.Stop), nameof(PaperPosition.Multiplier),
            nameof(PaperPosition.EntryCost), nameof(PaperPosition.MarkPrice),
            nameof(PaperPosition.MaxFavorable), nameof(PaperPosition.MaxAdverse), nameof(PaperPosition.TargetPrice),
            nameof(PaperPosition.RiskPerUnit),
        })
        {
            builder.Property(name).HasPrecision(18, 6);
        }

        builder.Property(p => p.ProtectionVersion).HasMaxLength(40);
        builder.Property(p => p.Features).AsJson();
        builder.Ignore(p => p.UnrealizedProfit);
        builder.Ignore(p => p.Notional);
        builder.Ignore(p => p.ExtremePrice);
        builder.Ignore(p => p.FeatureVector);
    }
}

internal sealed class PaperFillConfiguration : IEntityTypeConfiguration<PaperFill>
{
    public void Configure(EntityTypeBuilder<PaperFill> builder)
    {
        builder.ToTable("PaperFills");
        builder.HasKey(f => f.Id);
        builder.Property(f => f.Symbol).HasMaxLength(30);
        builder.Property(f => f.Side).HasConversion<string>().HasMaxLength(10);
        builder.Property(f => f.Reason).HasMaxLength(100);
        builder.Property(f => f.StrategyKey).HasMaxLength(50);
        builder.Property(f => f.Mode).HasConversion<string>().HasMaxLength(10).HasDefaultValue(Domain.Execution.ExecutionMode.Paper);
        builder.Property(f => f.Price).HasPrecision(18, 6);
        builder.Property(f => f.Cost).HasPrecision(18, 4);
        builder.Property(f => f.RealizedProfit).HasPrecision(18, 4);
        builder.HasIndex(f => f.Time);
    }
}

internal sealed class ExecutionSettingsConfiguration : IEntityTypeConfiguration<Domain.Execution.ExecutionSettings>
{
    public void Configure(EntityTypeBuilder<Domain.Execution.ExecutionSettings> builder)
    {
        builder.ToTable("ExecutionSettings");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Mode).HasConversion<string>().HasMaxLength(10);
        builder.Property(s => s.ChangedBy).HasMaxLength(100);
    }
}

internal sealed class TradingDecisionConfiguration : IEntityTypeConfiguration<TradingDecision>
{
    public void Configure(EntityTypeBuilder<TradingDecision> builder)
    {
        builder.ToTable("TradingDecisions");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Mode).HasConversion<string>().HasMaxLength(10);
        builder.Property(d => d.Signal).HasConversion<string>().HasMaxLength(10);
        builder.Property(d => d.Outcome).HasConversion<string>().HasMaxLength(10);
        builder.Property(d => d.Symbol).HasMaxLength(20);
        builder.Property(d => d.Contract).HasMaxLength(30);
        builder.Property(d => d.StrategyKey).HasMaxLength(50);
        builder.Property(d => d.Detail).HasMaxLength(1000);
        builder.Property(d => d.Sizing).HasMaxLength(500);
        builder.Property(d => d.Price).HasPrecision(18, 6);
        builder.Property(d => d.Stop).HasPrecision(18, 6);
        builder.Property(d => d.Parameters).AsJson();
        builder.Property(d => d.Features).AsJson();
        builder.Property(d => d.CodeVersion).HasMaxLength(100);
        builder.Property(d => d.ClientOrderId).HasMaxLength(64);
        builder.HasIndex(d => new { d.Mode, d.Time });
    }
}

internal sealed class OrderIntentConfiguration : IEntityTypeConfiguration<Domain.Execution.OrderIntent>
{
    public void Configure(EntityTypeBuilder<Domain.Execution.OrderIntent> builder)
    {
        builder.ToTable("OrderIntents");
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).ValueGeneratedNever();
        builder.Property(i => i.ClientOrderId).HasMaxLength(64);
        builder.HasIndex(i => i.ClientOrderId).IsUnique();
        builder.Property(i => i.Mode).HasConversion<string>().HasMaxLength(10);
        builder.Property(i => i.Purpose).HasConversion<string>().HasMaxLength(10);
        builder.Property(i => i.Side).HasConversion<string>().HasMaxLength(10);
        builder.Property(i => i.Status).HasConversion<string>().HasMaxLength(15);
        builder.Property(i => i.Symbol).HasMaxLength(30);
        builder.Property(i => i.StrategyKey).HasMaxLength(50);
        builder.Property(i => i.Reason).HasMaxLength(100);
        builder.Property(i => i.Message).HasMaxLength(500);
        builder.Property(i => i.ReferencePrice).HasPrecision(18, 6);
        builder.Property(i => i.StopLoss).HasPrecision(18, 6);
        builder.Property(i => i.FillPrice).HasPrecision(18, 6);
        builder.Ignore(i => i.Slippage);
        builder.Ignore(i => i.IsOpen);
        builder.HasIndex(i => new { i.Mode, i.Status });
    }
}

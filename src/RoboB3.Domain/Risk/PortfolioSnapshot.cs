using RoboB3.Domain.Common;
using RoboB3.Domain.MarketData;

namespace RoboB3.Domain.Risk;

/// <param name="Quantity">Quantidade com sinal: positiva se comprada, negativa se vendida.</param>
/// <param name="OpenRisk">
/// Quanto esta posição ainda perde se o stop executar agora, na moeda da conta. Nulo quando a posição está
/// sem stop: risco sem teto não é zero, e tratá-lo como zero liberaria exposição justamente no caso pior.
/// </param>
public sealed record PositionExposure(string Symbol, AssetClass AssetClass, int Quantity, decimal MarketValue, decimal? OpenRisk = null);

/// <summary>Fotografia da carteira usada nas checagens de risco.</summary>
public sealed record PortfolioSnapshot
{
    public PortfolioSnapshot(
        decimal equity,
        decimal startOfDayEquity,
        decimal peakEquity,
        IReadOnlyList<PositionExposure> positions)
    {
        Equity = Guard.NotNegative(equity, nameof(equity));
        StartOfDayEquity = Guard.Positive(startOfDayEquity, nameof(startOfDayEquity));
        PeakEquity = Guard.Positive(peakEquity, nameof(peakEquity));
        Positions = positions ?? throw new ArgumentNullException(nameof(positions));
    }

    public decimal Equity { get; }

    public decimal StartOfDayEquity { get; }

    public decimal PeakEquity { get; }

    public IReadOnlyList<PositionExposure> Positions { get; }

    public decimal DailyLossPercent => Math.Max(0m, (StartOfDayEquity - Equity) / StartOfDayEquity * 100m);

    public decimal DrawdownPercent => Math.Max(0m, (PeakEquity - Equity) / PeakEquity * 100m);

    public PositionExposure? FindPosition(string symbol) =>
        Positions.FirstOrDefault(p => string.Equals(p.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
}

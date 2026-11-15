using RoboB3.Domain.Common;
using RoboB3.Domain.MarketData;

namespace RoboB3.Domain.Trading;

/// <summary>Intenção de ordem, antes de passar pelo gestor de risco.</summary>
public sealed record OrderRequest
{
    /// <param name="riskAtStop">
    /// Perda estimada, na moeda da conta, se o stop desta ordem executar. Nulo quando a entrada não tem stop
    /// — e aí o risco não pode ser medido, o que o gestor de risco trata como bloqueio quando o teto
    /// agregado está ligado.
    /// </param>
    public OrderRequest(string symbol, AssetClass assetClass, OrderSide side, int quantity, decimal price, decimal? riskAtStop = null)
    {
        Symbol = Guard.NotBlank(symbol, nameof(symbol)).ToUpperInvariant();
        AssetClass = assetClass;
        Side = side;
        Quantity = Guard.Positive(quantity, nameof(quantity));
        Price = Guard.Positive(price, nameof(price));
        RiskAtStop = riskAtStop is null ? null : Guard.NotNegative(riskAtStop.Value, nameof(riskAtStop));
    }

    public string Symbol { get; }

    public AssetClass AssetClass { get; }

    public OrderSide Side { get; }

    public int Quantity { get; }

    public decimal Price { get; }

    /// <summary>Perda estimada se o stop desta ordem executar; nulo quando a entrada não tem stop.</summary>
    public decimal? RiskAtStop { get; }

    public decimal Notional => Quantity * Price;

    public int SignedQuantity => Side == OrderSide.Buy ? Quantity : -Quantity;
}

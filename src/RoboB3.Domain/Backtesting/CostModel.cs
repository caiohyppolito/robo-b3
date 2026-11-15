using RoboB3.Domain.Common;

namespace RoboB3.Domain.Backtesting;

/// <summary>
/// Custos por ordem. Os padrões aproximam a Clear (corretagem zero) e as taxas da B3;
/// confira a tabela vigente e ajuste se necessário.
/// </summary>
public sealed record CostModel
{
    public CostModel(decimal brokeragePerOrder, decimal feesPercent, decimal slippageTicks, decimal futuresFeePerContract)
    {
        BrokeragePerOrder = Guard.NotNegative(brokeragePerOrder, nameof(brokeragePerOrder));
        FeesPercent = Guard.NotNegative(feesPercent, nameof(feesPercent));
        SlippageTicks = Guard.NotNegative(slippageTicks, nameof(slippageTicks));
        FuturesFeePerContract = Guard.NotNegative(futuresFeePerContract, nameof(futuresFeePerContract));
    }

    /// <summary>Corretagem fixa por ordem (Clear: R$ 0).</summary>
    public decimal BrokeragePerOrder { get; }

    /// <summary>Emolumentos + liquidação da B3 sobre o volume, em % (ações/ETFs).</summary>
    public decimal FeesPercent { get; }

    /// <summary>
    /// Diferença média entre o preço esperado e o executado, contada em ticks do próprio ativo.
    /// Em ticks, e não em percentual do preço: 0,05% do preço são R$ 0,015 numa ação de R$ 30 (cerca de 1 tick),
    /// mas 97 pontos no mini índice a 193.000 (19 ticks), o que inviabilizava qualquer stop curto em futuros.
    /// </summary>
    public decimal SlippageTicks { get; }

    /// <summary>Taxas da B3 por contrato futuro (por lado).</summary>
    public decimal FuturesFeePerContract { get; }

    public static CostModel Default { get; } = new(0m, 0.03m, 1m, 0.50m);

    /// <summary>
    /// Custo que varia com o tamanho, por unidade e por lado (um contrato futuro, uma ação).
    /// A corretagem fica de fora porque é por ordem, não por unidade.
    /// </summary>
    public decimal VariableCostPerUnit(decimal unitNotional, bool isFuture) =>
        isFuture ? FuturesFeePerContract : unitNotional * FeesPercent / 100m;

    /// <summary>Piora de preço esperada ao executar o stop, em dinheiro por unidade.</summary>
    public decimal SlippagePerUnit(decimal tickSize, decimal multiplier) => SlippageTicks * tickSize * multiplier;

    /// <summary>
    /// Quanto o preço precisa andar a favor, por unidade, para a operação empatar: taxas de ida e volta mais
    /// o slippage da saída. É o colchão do stop de empate — entrada não é resultado zero, porque esses custos
    /// já foram pagos. A corretagem fica de fora porque é por ordem, não por unidade.
    /// </summary>
    public decimal BreakevenCushion(decimal price, decimal multiplier, decimal tickSize, bool isFuture)
    {
        if (multiplier <= 0)
        {
            return 0m;
        }

        var perUnit = (2m * VariableCostPerUnit(price * multiplier, isFuture)) + SlippagePerUnit(tickSize, multiplier);
        return perUnit / multiplier;
    }

    public decimal OrderCost(decimal notional, int quantity, bool isFuture) =>
        BrokeragePerOrder + (isFuture ? quantity * FuturesFeePerContract : notional * FeesPercent / 100m);

    /// <summary>
    /// Preço de execução piorado pelo slippage (compra mais caro, vende mais barato), em ticks do ativo.
    /// O resultado volta no tick, porque na corretora não existe execução fora dele.
    /// </summary>
    public decimal Fill(decimal price, bool isBuy, decimal tickSize) =>
        InstrumentSpec.RoundToTick(price + ((isBuy ? 1 : -1) * SlippageTicks * tickSize), tickSize);
}

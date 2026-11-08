using RoboB3.Domain.Backtesting;
using RoboB3.Domain.MarketData;
using RoboB3.Domain.Risk;
using RoboB3.Domain.Trading;

namespace RoboB3.Domain.Tests;

public class PositionSizerCostTests
{
    private static readonly InstrumentSpec Win = new("WINZ26", AssetClass.Future, 1, 0.20m, true);
    private static readonly RiskLimits Limites = new(2, 15, 100, 5, 50);

    // Clear: corretagem zero, R$ 0,50 de taxa da B3 por contrato e por lado, 1 tick de slippage.
    private static readonly CostModel Custos = new(0m, 0.03m, 1m, 0.50m);

    [Fact]
    public void Com_custos_a_perda_planejada_por_contrato_e_maior()
    {
        // Stop de 100 pontos no WIN: 100 × R$ 0,20 = R$ 20,00 de oscilação.
        // Mais 1 tick de slippage (5 × 0,20 = R$ 1,00) e R$ 0,50 de taxa em cada lado: R$ 22,00.
        var semCustos = PositionSizer.Size(170_000m, 100m, 100_000m, 1m, Win, Limites);
        var comCustos = PositionSizer.Size(170_000m, 100m, 100_000m, 1m, Win, Limites, costs: Custos);

        Assert.Equal(50, semCustos);   // R$ 1.000 ÷ R$ 20,00
        Assert.Equal(45, comCustos);   // R$ 1.000 ÷ R$ 22,00
        Assert.True(comCustos < semCustos, "ignorar custos faz o robô arriscar mais do que o autorizado");
    }

    [Fact]
    public void A_perda_real_no_stop_cabe_no_orcamento()
    {
        const decimal orcamento = 1_000m;
        var q = PositionSizer.Size(170_000m, 100m, 100_000m, 1m, Win, Limites, costs: Custos);

        var perdaReal = (q * 100m * Win.Multiplier)
            + (q * Custos.SlippagePerUnit(Win.TickSize, Win.Multiplier))
            + (2m * q * Custos.VariableCostPerUnit(170_000m * Win.Multiplier, isFuture: true));

        Assert.True(perdaReal <= orcamento, $"perda real {perdaReal} estourou o orçamento {orcamento}");
    }

    [Fact]
    public void Custo_que_consome_todo_o_risco_impede_a_operacao()
    {
        // Risco de 0,01% sobre R$ 1.000 = R$ 0,10, menos que a corretagem de ida e volta.
        var caro = new CostModel(brokeragePerOrder: 5m, 0m, 0m, 0m);

        var sizing = PositionSizer.Explain(170_000m, 100m, 1_000m, 0.01m, Win, Limites, costs: caro);

        Assert.Equal(0, sizing.Quantity);
        Assert.Contains("consome o risco autorizado", sizing.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void Em_acao_o_custo_por_unidade_acompanha_o_preco()
    {
        var acao = new InstrumentSpec("PETR4", AssetClass.Stock, 100, 1m, false);

        var barato = Custos.VariableCostPerUnit(30m, isFuture: false);
        var caro = Custos.VariableCostPerUnit(60m, isFuture: false);

        Assert.Equal(30m * 0.03m / 100m, barato);
        Assert.True(caro > barato, "emolumentos são sobre o volume, então dobram com o preço");
        Assert.True(PositionSizer.Size(30m, 1m, 100_000m, 1m, acao, Limites, costs: Custos) > 0);
    }
}

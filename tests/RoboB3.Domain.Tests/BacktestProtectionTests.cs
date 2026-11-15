using RoboB3.Domain.Analysis;
using RoboB3.Domain.Backtesting;
using RoboB3.Domain.MarketData;
using RoboB3.Domain.Risk;
using RoboB3.Domain.Strategies;

namespace RoboB3.Domain.Tests;

/// <summary>
/// A proteção da posição aberta dentro do motor de backtest — é aqui que se vê se ela paga, porque é a mesma
/// política que o robô usa em conta real.
/// </summary>
public class BacktestProtectionTests
{
    private static readonly InstrumentSpec Stock = new("TEST3", AssetClass.Stock, 1, 1m, AllowShort: false);
    private static readonly StrategyParameters NoParameters = new(new Dictionary<string, decimal>());

    private static BacktestSettings Settings(ProtectionSettings? protection = null) =>
        new(
            initialCapital: 100_000m,
            riskPerTradePercent: 1m,
            limits: new RiskLimits(10m, 50m, 100m, 5, 2),
            costs: new CostModel(0, 0, 0, 0),
            riskFreeRatePercent: 0m,
            applyTaxes: false,
            flattenAtDayEnd: false,
            protection: protection);

    /// <summary>
    /// Entra comprada uma única vez, com stop a 5 do fechamento, e nunca mais mexe no stop: quem move é a
    /// proteção. Uma vez só para o teste medir uma operação, e não a reentrada depois do stop.
    /// </summary>
    private static ScriptedStrategy BuyOnce() =>
        new((h, position) => position.Direction == PositionDirection.Long
            ? new StrategySignal(PositionDirection.Long)
            : h.Count <= 3
                ? new StrategySignal(PositionDirection.Long, h.Current.Close - 5m)
                : StrategySignal.Flat);

    /// <summary>Sobe 100 → 120 e depois desaba para 95: o teste mede quanto do ganho sobrevive.</summary>
    private static List<Bar> RiseThenCrash()
    {
        var closes = new List<decimal>();
        for (var price = 100m; price <= 120m; price += 2m)
        {
            closes.Add(price);
        }

        closes.Add(95m);
        closes.Add(95m);
        return TestBars.FromCloses([.. closes]);
    }

    [Fact]
    public void Sem_protecao_a_queda_devolve_o_ganho()
    {
        var result = BacktestEngine.Run(RiseThenCrash(), BuyOnce(), NoParameters, Stock, Settings());

        var trade = Assert.Single(result.Trades);
        Assert.Equal("stop", trade.ExitReason);
        // Saiu no stop original, 5 abaixo da entrada: a alta inteira voltou e a operação ainda perdeu.
        Assert.True(trade.NetProfit < 0, $"esperava prejuízo sem proteção, deu {trade.NetProfit}");
    }

    [Fact]
    public void Com_acompanhamento_a_mesma_queda_sai_no_lucro()
    {
        var protection = new ProtectionSettings(TrailMode.Percent, activateAtR: 1m, percentOfPrice: 3m, minStepFraction: 0.125m);

        var result = BacktestEngine.Run(RiseThenCrash(), BuyOnce(), NoParameters, Stock, Settings(protection));

        var trade = Assert.Single(result.Trades);
        Assert.Equal("stop", trade.ExitReason);
        // Mesmos dados, mesma estratégia, mesmo risco: só o stop subiu junto com o preço.
        Assert.True(trade.NetProfit > 0, $"esperava lucro com acompanhamento, deu {trade.NetProfit}");
    }

    [Fact]
    public void Empate_transforma_a_perda_em_resultado_perto_de_zero()
    {
        // Sobe 1 R (5 pontos) e volta para baixo da entrada: com o empate ligado, a saída é no preço de
        // entrada mais os custos, em vez de 1 R de prejuízo.
        var bars = TestBars.FromCloses(100, 100, 100, 106, 106, 94, 94);
        var protection = new ProtectionSettings(TrailMode.Off, breakevenAtR: 1m, coverCostsAtBreakeven: false);

        var result = BacktestEngine.Run(bars, BuyOnce(), NoParameters, Stock, Settings(protection));

        var trade = Assert.Single(result.Trades);
        Assert.Equal("stop", trade.ExitReason);
        Assert.Equal(trade.EntryPrice, trade.ExitPrice);
        Assert.Equal(0m, trade.NetProfit);
    }

    [Fact]
    public void O_stop_que_a_protecao_moveu_nunca_volta_para_tras()
    {
        // Sobe, cai de volta ao ponto de partida e sobe de novo: o stop que foi instalado no topo não é
        // desfeito pela queda — a catraca vale dentro do motor, não só na política isolada.
        var bars = TestBars.FromCloses(100, 100, 100, 112, 103, 112, 103, 90);
        var protection = new ProtectionSettings(TrailMode.Percent, activateAtR: 1m, percentOfPrice: 3m);

        var result = BacktestEngine.Run(bars, BuyOnce(), NoParameters, Stock, Settings(protection));

        var trade = Assert.Single(result.Trades);
        Assert.Equal("stop", trade.ExitReason);
        Assert.True(trade.ExitPrice > trade.EntryPrice, $"esperava saída acima da entrada, deu {trade.ExitPrice}");
    }

    [Fact]
    public void A_protecao_nao_usa_a_barra_que_ainda_nao_fechou()
    {
        // O stop calculado com o extremo da barra N só pode valer da barra N+1 em diante. Se valesse já na
        // própria barra, a mínima dela executaria um stop que ainda não existia quando ela começou.
        var bars = TestBars.FromCloses(100, 100, 100, 112);
        var protection = new ProtectionSettings(TrailMode.Percent, activateAtR: 1m, percentOfPrice: 3m);

        var result = BacktestEngine.Run(bars, BuyOnce(), NoParameters, Stock, Settings(protection));

        var trade = Assert.Single(result.Trades);
        Assert.Equal("fim do período", trade.ExitReason);
    }
}

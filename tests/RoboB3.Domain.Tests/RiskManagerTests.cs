using RoboB3.Domain.MarketData;
using RoboB3.Domain.Risk;
using RoboB3.Domain.Trading;

namespace RoboB3.Domain.Tests;

public class RiskManagerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 6, 13, 0, 0, TimeSpan.Zero);
    private static readonly RiskLimits Limits = new(2m, 15m, 20m, 3, 2);

    private static TradingState Running()
    {
        var state = TradingState.CreateHalted(Now);
        state.Resume("teste", Now);
        return state;
    }

    private static PortfolioSnapshot Portfolio(decimal equity = 100_000m, params PositionExposure[] positions) =>
        new(equity, 100_000m, 100_000m, positions);

    [Fact]
    public void Aprova_ordem_dentro_dos_limites()
    {
        var order = new OrderRequest("PETR4", AssetClass.Stock, OrderSide.Buy, 500, 38m);

        var decision = RiskManager.Evaluate(order, Portfolio(), Limits, Running());

        Assert.True(decision.IsApproved);
    }

    [Fact]
    public void Rejeita_quando_robo_esta_travado()
    {
        var order = new OrderRequest("PETR4", AssetClass.Stock, OrderSide.Buy, 100, 38m);

        var decision = RiskManager.Evaluate(order, Portfolio(), Limits, TradingState.CreateHalted(Now));

        Assert.False(decision.IsApproved);
        Assert.Contains(decision.Violations, v => v.StartsWith("Robô travado", StringComparison.Ordinal));
    }

    [Fact]
    public void Rejeita_exposicao_acima_do_limite_por_ativo()
    {
        // 20% de 100 mil = 20 mil; 600 x 38 = 22.800.
        var order = new OrderRequest("PETR4", AssetClass.Stock, OrderSide.Buy, 600, 38m);

        var decision = RiskManager.Evaluate(order, Portfolio(), Limits, Running());

        Assert.False(decision.IsApproved);
    }

    [Fact]
    public void Considera_posicao_existente_no_calculo_de_exposicao()
    {
        var existing = new PositionExposure("PETR4", AssetClass.Stock, 400, 15_200m);
        var order = new OrderRequest("PETR4", AssetClass.Stock, OrderSide.Buy, 200, 38m);

        var decision = RiskManager.Evaluate(order, Portfolio(100_000m, existing), Limits, Running());

        Assert.False(decision.IsApproved);
    }

    [Fact]
    public void Rejeita_nova_posicao_quando_limite_de_posicoes_atingido()
    {
        var positions = new[]
        {
            new PositionExposure("VALE3", AssetClass.Stock, 100, 6_000m),
            new PositionExposure("ITUB4", AssetClass.Stock, 100, 3_500m),
            new PositionExposure("BBAS3", AssetClass.Stock, 100, 2_800m),
        };
        var order = new OrderRequest("PETR4", AssetClass.Stock, OrderSide.Buy, 100, 38m);

        var decision = RiskManager.Evaluate(order, Portfolio(100_000m, positions), Limits, Running());

        Assert.Contains(decision.Violations, v => v.Contains("posições abertas", StringComparison.Ordinal));
    }

    [Fact]
    public void Rejeita_contratos_futuros_acima_do_limite()
    {
        var existing = new PositionExposure("WDO", AssetClass.Future, 1, 0m);
        var order = new OrderRequest("WIN", AssetClass.Future, OrderSide.Sell, 2, 130_000m);

        var decision = RiskManager.Evaluate(order, Portfolio(100_000m, existing), Limits, Running());

        Assert.Contains(decision.Violations, v => v.Contains("contratos futuros", StringComparison.Ordinal));
    }

    [Fact]
    public void Zerar_posicao_e_sempre_permitido_mesmo_travado()
    {
        var existing = new PositionExposure("WIN", AssetClass.Future, -2, 0m);
        var order = new OrderRequest("WIN", AssetClass.Future, OrderSide.Buy, 2, 130_000m);
        var lossDay = new PortfolioSnapshot(90_000m, 100_000m, 100_000m, [existing]);

        var decision = RiskManager.Evaluate(order, lossDay, Limits, TradingState.CreateHalted(Now));

        Assert.True(decision.IsApproved);
    }

    [Fact]
    public void Virar_a_mao_nao_e_tratado_como_reducao()
    {
        var existing = new PositionExposure("WIN", AssetClass.Future, -1, 0m);
        var order = new OrderRequest("WIN", AssetClass.Future, OrderSide.Buy, 2, 130_000m);

        var decision = RiskManager.Evaluate(order, Portfolio(100_000m, existing), Limits, TradingState.CreateHalted(Now));

        Assert.False(decision.IsApproved);
    }

    [Theory]
    [InlineData(98_000, 100_000, true)]
    [InlineData(98_500, 100_000, false)]
    public void Detecta_perda_diaria(decimal equity, decimal startOfDay, bool expectBreach)
    {
        var snapshot = new PortfolioSnapshot(equity, startOfDay, 100_000m, []);

        var breach = RiskManager.FindGlobalBreach(snapshot, Limits);

        Assert.Equal(expectBreach, breach is not null);
    }

    [Fact]
    public void Detecta_drawdown_a_partir_do_pico()
    {
        var snapshot = new PortfolioSnapshot(102_000m, 102_000m, 120_000m, []);

        var breach = RiskManager.FindGlobalBreach(snapshot, Limits);

        Assert.NotNull(breach);
        Assert.Contains("Drawdown", breach, StringComparison.Ordinal);
    }

    // ------------------------------------------------------- teto de risco agregado e correlação

    // Teto agregado de 3% de 100 mil = R$ 3.000; sub-teto por ativo e direção = 60% disso = R$ 1.800.
    private static readonly RiskLimits WithAggregate = new(2m, 15m, 100m, 5, 20, 3m, 60m);

    [Fact]
    public void Aprova_entrada_quando_o_risco_somado_cabe_no_teto()
    {
        var open = new PositionExposure("WDO", AssetClass.Future, 1, 0m, OpenRisk: 1_000m);
        var order = new OrderRequest("WIN", AssetClass.Future, OrderSide.Buy, 2, 130_000m, riskAtStop: 1_500m);

        var decision = RiskManager.Evaluate(order, Portfolio(100_000m, open), WithAggregate, Running());

        Assert.True(decision.IsApproved);
    }

    [Fact]
    public void Rejeita_entrada_que_estoura_o_risco_somado()
    {
        var open = new PositionExposure("WDO", AssetClass.Future, 1, 0m, OpenRisk: 2_000m);
        var order = new OrderRequest("WIN", AssetClass.Future, OrderSide.Buy, 2, 130_000m, riskAtStop: 1_500m);

        var decision = Evaluate(open, order, WithAggregate);

        Assert.False(decision.IsApproved);
        Assert.Contains(decision.Violations, v => v.Contains("Risco em jogo de", StringComparison.Ordinal));
    }

    [Fact]
    public void Posicao_com_stop_acima_da_entrada_nao_ocupa_o_teto()
    {
        // O trailing já levou o stop para o lucro: o risco atual dela é zero e não bloqueia entrada nova.
        // Medido pelo risco INICIAL (2.000, como no teste acima), a mesma entrada de 1.700 seria recusada.
        var open = new PositionExposure("WDO", AssetClass.Future, 1, 0m, OpenRisk: 0m);
        var order = new OrderRequest("WIN", AssetClass.Future, OrderSide.Buy, 2, 130_000m, riskAtStop: 1_700m);

        var decision = RiskManager.Evaluate(order, Portfolio(100_000m, open), WithAggregate, Running());

        Assert.True(decision.IsApproved);
    }

    [Fact]
    public void Rejeita_concentracao_no_mesmo_ativo_e_direcao()
    {
        // 1.500 de risco comprado em WIN mais 500 passa do sub-teto de 1.800, embora caiba no agregado de 3.000.
        var open = new PositionExposure("WIN", AssetClass.Future, 2, 0m, OpenRisk: 1_500m);
        var order = new OrderRequest("WIN", AssetClass.Future, OrderSide.Buy, 1, 130_000m, riskAtStop: 500m);

        var decision = Evaluate(open, order, WithAggregate);

        Assert.False(decision.IsApproved);
        Assert.Contains(decision.Violations, v => v.Contains("sub-teto", StringComparison.Ordinal));
    }

    [Fact]
    public void Direcao_contraria_nao_conta_para_o_sub_teto_de_correlacao()
    {
        var open = new PositionExposure("WIN", AssetClass.Future, -2, 0m, OpenRisk: 1_500m);
        var order = new OrderRequest("WIN", AssetClass.Future, OrderSide.Buy, 1, 130_000m, riskAtStop: 500m);

        var decision = RiskManager.Evaluate(order, Portfolio(100_000m, open), WithAggregate, Running());

        Assert.True(decision.IsApproved);
    }

    [Fact]
    public void Bloqueia_entrada_nova_quando_posicao_que_tinha_stop_esta_sem()
    {
        // Risco que era medido e deixou de ser não vale zero: entradas novas param até haver stop.
        var open = new PositionExposure("WDO", AssetClass.Future, 1, 0m, OpenRisk: null);
        var order = new OrderRequest("WIN", AssetClass.Future, OrderSide.Buy, 1, 130_000m, riskAtStop: 100m);

        var decision = Evaluate(open, order, WithAggregate);

        Assert.False(decision.IsApproved);
        Assert.Contains(decision.Violations, v => v.Contains("abriu com stop e está sem", StringComparison.Ordinal));
    }

    [Fact]
    public void Zerar_posicao_continua_permitido_com_o_teto_agregado_estourado()
    {
        // A invariante do projeto: ordem que só reduz posição nunca é bloqueada, por nenhum limite.
        var open = new PositionExposure("WIN", AssetClass.Future, 2, 0m, OpenRisk: null);
        var order = new OrderRequest("WIN", AssetClass.Future, OrderSide.Sell, 2, 130_000m);

        var decision = RiskManager.Evaluate(order, Portfolio(100_000m, open), WithAggregate, TradingState.CreateHalted(Now));

        Assert.True(decision.IsApproved);
    }

    [Fact]
    public void Entrada_sem_stop_nao_e_barrada_pelo_teto_agregado()
    {
        // O orçamento é de risco ATÉ O STOP. Entrada sem stop não entra nessa conta — e isso é limitação
        // declarada do teto: ela é contida pela exposição por ativo, pelo teto de contratos, pela perda
        // diária e pelo drawdown. Misturar as duas coisas desligaria o "comprar e segurar" sem dizer.
        var order = new OrderRequest("WIN", AssetClass.Future, OrderSide.Buy, 1, 130_000m);

        var decision = RiskManager.Evaluate(order, Portfolio(), WithAggregate, Running());

        Assert.True(decision.IsApproved);
    }

    [Fact]
    public void Teto_agregado_em_cem_por_cento_desliga_a_checagem()
    {
        // É o valor dos limites avulsos (backtest de um ativo, treino da IA), onde não há carteira a somar:
        // nem a posição desprotegida bloqueia.
        var open = new PositionExposure("WDO", AssetClass.Future, 1, 0m, OpenRisk: null);
        var order = new OrderRequest("WIN", AssetClass.Future, OrderSide.Buy, 1, 130_000m);

        var decision = RiskManager.Evaluate(order, Portfolio(100_000m, open), Limits, Running());

        Assert.True(decision.IsApproved);
    }

    private static RiskDecision Evaluate(PositionExposure open, OrderRequest order, RiskLimits limits) =>
        RiskManager.Evaluate(order, Portfolio(100_000m, open), limits, Running());
}

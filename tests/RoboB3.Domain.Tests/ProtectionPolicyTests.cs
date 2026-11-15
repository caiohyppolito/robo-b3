using RoboB3.Domain.Backtesting;
using RoboB3.Domain.Risk;
using RoboB3.Domain.Strategies;

namespace RoboB3.Domain.Tests;

public class ProtectionPolicyTests
{
    // Ações: tick de R$ 0,01. Entrada a 100, stop a 98 → R = 2,00.
    private const decimal Tick = 0.01m;

    private static ProtectionSettings Percent(
        decimal activateAtR = 1m,
        decimal percent = 2m,
        decimal minStep = 0.125m,
        decimal? breakeven = null,
        bool coverCosts = true) =>
        new(TrailMode.Percent, activateAtR, percentOfPrice: percent, minStepFraction: minStep, breakevenAtR: breakeven,
            coverCostsAtBreakeven: coverCosts);

    private static ProtectionContext Long(
        decimal extreme,
        decimal price,
        decimal? stop = 98m,
        decimal risk = 2m,
        decimal? atr = null,
        decimal cost = 0m) =>
        new(PositionDirection.Long, 100m, stop, risk, extreme, price, Tick, atr, cost);

    [Fact]
    public void Nao_mexe_antes_do_avanco_de_ativacao()
    {
        // Avançou 1,80 de um R de 2,00: ainda não chegou a 1 R.
        var adjustment = ProtectionPolicy.Next(Long(extreme: 101.80m, price: 101.80m), Percent());

        Assert.False(adjustment.Moves);
        Assert.Equal(ProtectionPolicy.ReasonWaiting, adjustment.Reason);
    }

    [Fact]
    public void Acompanha_o_extremo_depois_da_ativacao()
    {
        // Extremo em 104 (2 R de avanço), distância de 2% de 104 = 2,08 → stop candidato 101,92.
        var adjustment = ProtectionPolicy.Next(Long(extreme: 104m, price: 104m), Percent());

        Assert.True(adjustment.Moves);
        Assert.Equal(ProtectionPolicy.ReasonTrailing, adjustment.Reason);
        Assert.Equal(101.92m, adjustment.Stop);
    }

    [Fact]
    public void Nunca_afrouxa_um_stop_ja_aceito()
    {
        // O stop atual (103) já é melhor que o candidato (101,92): volatilidade maior não empurra o stop para trás.
        var adjustment = ProtectionPolicy.Next(Long(extreme: 104m, price: 104m, stop: 103m), Percent());

        Assert.False(adjustment.Moves);
        Assert.Equal(ProtectionPolicy.ReasonNoImprovement, adjustment.Reason);
    }

    [Fact]
    public void Nao_mexe_por_ganho_abaixo_do_passo_minimo()
    {
        // Candidato 101,92 contra stop atual 101,90: ganho de 0,02 contra passo mínimo de 2,08 x 0,125 = 0,26.
        var adjustment = ProtectionPolicy.Next(Long(extreme: 104m, price: 104m, stop: 101.90m), Percent());

        Assert.False(adjustment.Moves);
        Assert.Equal(ProtectionPolicy.ReasonShortStep, adjustment.Reason);
    }

    [Fact]
    public void Arredonda_o_stop_para_longe_do_preco()
    {
        // Distância de 2% de 103,333 = 2,0667 → candidato 101,2666. Para o tick, vai para BAIXO (101,26),
        // porque arredondar para dentro deixaria o stop mais apertado do que a fórmula pediu.
        var adjustment = ProtectionPolicy.Next(Long(extreme: 103.333m, price: 103.333m), Percent());

        Assert.Equal(101.26m, adjustment.Stop);
    }

    [Fact]
    public void Empate_cobre_os_custos_de_ida_e_volta()
    {
        // Avanço de 1 R com o acompanhamento desligado: o stop vai para a entrada MAIS o custo, porque
        // entrada não é resultado zero — taxas e slippage já foram pagos.
        var settings = new ProtectionSettings(TrailMode.Off, breakevenAtR: 1m);

        var adjustment = ProtectionPolicy.Next(Long(extreme: 102m, price: 102m, cost: 0.07m), settings);

        Assert.Equal(ProtectionPolicy.ReasonBreakeven, adjustment.Reason);
        Assert.Equal(100.07m, adjustment.Stop);
    }

    [Fact]
    public void Entre_empate_e_acompanhamento_vale_o_mais_protetivo()
    {
        // Em 1 R de avanço, o empate (100) protege mais que o acompanhamento (102 - 2% de 102 = 99,96).
        var settings = Percent(breakeven: 1m, coverCosts: false);

        var adjustment = ProtectionPolicy.Next(Long(extreme: 102m, price: 102m), settings);

        Assert.Equal(ProtectionPolicy.ReasonBreakeven, adjustment.Reason);
        Assert.Equal(100m, adjustment.Stop);
    }

    [Fact]
    public void Folga_minima_respeita_o_spread_informado()
    {
        // Venda: o stop dispara no ask, não no último preço. Entrada 100, stop 102 (R = 2), extremo 90 e
        // preço de volta a 91. O candidato (90 + 2% de 91 = 91,82) melhora e tem 0,82 de folga do último
        // preço — mas com spread de 8 informado, o ask já está acima dele e o stop sairia na hora.
        var context = new ProtectionContext(PositionDirection.Short, 100m, 102m, 2m, 90m, 91m, Tick, MinClearance: 8m);

        var adjustment = ProtectionPolicy.Next(context, Percent());

        Assert.False(adjustment.Moves);
        Assert.Equal(ProtectionPolicy.ReasonTooClose, adjustment.Reason);
    }

    [Fact]
    public void Sem_spread_informado_a_folga_minima_e_um_tick()
    {
        var context = new ProtectionContext(PositionDirection.Short, 100m, 102m, 2m, 90m, 91m, Tick);

        var adjustment = ProtectionPolicy.Next(context, Percent());

        Assert.True(adjustment.Moves);
        Assert.Equal(91.82m, adjustment.Stop);
    }

    [Fact]
    public void Nao_coloca_stop_grudado_no_preco()
    {
        // O extremo subiu, mas o preço de agora voltou para baixo do candidato: mexer aqui fecharia a posição
        // na hora, e a proteção que já está instalada vale mais.
        var adjustment = ProtectionPolicy.Next(Long(extreme: 110m, price: 101m), Percent());

        Assert.False(adjustment.Moves);
        Assert.Equal(ProtectionPolicy.ReasonTooClose, adjustment.Reason);
    }

    [Fact]
    public void Modo_por_atr_sem_atr_nao_inventa_distancia()
    {
        var settings = new ProtectionSettings(TrailMode.Atr);

        var adjustment = ProtectionPolicy.Next(Long(extreme: 110m, price: 110m, atr: null), settings);

        Assert.False(adjustment.Moves);
        Assert.Equal(ProtectionPolicy.ReasonNoAtr, adjustment.Reason);
    }

    [Fact]
    public void Modo_por_atr_usa_multiplos_do_atr()
    {
        // ATR 1,50 x 2 = 3,00 de distância; extremo 106 → stop 103.
        var settings = new ProtectionSettings(TrailMode.Atr, atrMultiple: 2m);

        var adjustment = ProtectionPolicy.Next(Long(extreme: 106m, price: 106m, atr: 1.50m), settings);

        Assert.Equal(103m, adjustment.Stop);
    }

    [Fact]
    public void Posicao_sem_stop_usa_a_distancia_como_referencia()
    {
        // Sem stop inicial não há R. A distância (2% de 103 = 2,06) serve de régua: avanço de 3 passa de 1x,
        // então a posição ganha proteção em vez de ficar descoberta para sempre.
        var adjustment = ProtectionPolicy.Next(Long(extreme: 103m, price: 103m, stop: null, risk: 0m), Percent());

        Assert.True(adjustment.Moves);
        Assert.Equal(100.94m, adjustment.Stop);
    }

    [Fact]
    public void Posicao_vendida_desce_o_stop()
    {
        // Entrada 100, stop 102 (R = 2). Extremo em 96 (2 R), distância 2% de 96 = 1,92 → stop 97,92.
        var context = new ProtectionContext(PositionDirection.Short, 100m, 102m, 2m, 96m, 96m, Tick);

        var adjustment = ProtectionPolicy.Next(context, Percent());

        Assert.Equal(97.92m, adjustment.Stop);
    }

    [Fact]
    public void Proteção_desligada_nao_mexe_em_nada()
    {
        var adjustment = ProtectionPolicy.Next(Long(extreme: 120m, price: 120m), ProtectionSettings.Disabled);

        Assert.False(adjustment.Moves);
        Assert.Equal(ProtectionPolicy.ReasonDisabled, adjustment.Reason);
    }

    // ----------------------------------------------------------------- risco em jogo

    [Fact]
    public void Risco_em_jogo_e_a_distancia_do_preco_ao_stop()
    {
        // WIN: 2 contratos, 300 pontos até o stop, R$ 0,20 por ponto = R$ 120.
        var risk = ProtectionPolicy.OpenRisk(PositionDirection.Long, 130_000m, 129_700m, 2, 0.20m, 300m);

        Assert.Equal(120m, risk);
    }

    [Fact]
    public void Risco_em_jogo_e_zero_com_o_stop_acima_da_entrada()
    {
        // Stop já acima do preço de referência: o que está em jogo ali é lucro travado, não risco.
        var risk = ProtectionPolicy.OpenRisk(PositionDirection.Long, 130_000m, 130_500m, 2, 0.20m, 300m);

        Assert.Equal(0m, risk);
    }

    [Fact]
    public void Risco_em_jogo_de_posicao_que_perdeu_o_stop_e_desconhecido()
    {
        // Nasceu com 300 pontos de risco e está sem stop: a proteção sumiu, e isso não vale zero.
        Assert.Null(ProtectionPolicy.OpenRisk(PositionDirection.Long, 130_000m, null, 2, 0.20m, 300m));
    }

    [Fact]
    public void Posicao_que_nunca_teve_stop_nao_ocupa_o_orcamento_de_risco_ate_o_stop()
    {
        // "Comprar e segurar" é escolha de estratégia, não anomalia: quem a contém são os limites de
        // exposição por ativo, de contratos, de perda diária e de drawdown.
        Assert.Equal(0m, ProtectionPolicy.OpenRisk(PositionDirection.Long, 130_000m, null, 2, 0.20m, 0m));
    }

    // ----------------------------------------------------------------- conciliação com a corretora

    [Fact]
    public void Stop_igual_ao_da_corretora_nao_gera_acao()
    {
        var reconciliation = ProtectionPolicy.Reconcile(PositionDirection.Long, 98m, 98.004m, Tick);

        Assert.Equal(StopDivergence.None, reconciliation.Kind);
        Assert.False(reconciliation.NeedsReinstall);
    }

    [Fact]
    public void Stop_mais_protetivo_na_corretora_e_adotado_pelo_livro()
    {
        // Sem isto, a fórmula aprovaria como "melhora" um stop que na corretora já é melhor que ele.
        var reconciliation = ProtectionPolicy.Reconcile(PositionDirection.Long, 98m, 99m, Tick);

        Assert.Equal(StopDivergence.BrokerMoreProtective, reconciliation.Kind);
        Assert.Equal(99m, reconciliation.BookStop);
        Assert.False(reconciliation.NeedsReinstall);
    }

    [Fact]
    public void Stop_afrouxado_por_fora_e_reinstalado_e_nao_encerra_a_posicao()
    {
        var reconciliation = ProtectionPolicy.Reconcile(PositionDirection.Long, 98m, 95m, Tick);

        Assert.Equal(StopDivergence.BrokerLessProtective, reconciliation.Kind);
        Assert.Equal(98m, reconciliation.BookStop);
        Assert.True(reconciliation.NeedsReinstall);
    }

    [Fact]
    public void Posicao_sem_stop_na_corretora_pede_instalacao()
    {
        var reconciliation = ProtectionPolicy.Reconcile(PositionDirection.Long, 98m, null, Tick);

        Assert.Equal(StopDivergence.MissingAtBroker, reconciliation.Kind);
        Assert.True(reconciliation.NeedsReinstall);
    }

    [Fact]
    public void Posicao_que_nunca_teve_stop_nao_e_divergencia()
    {
        // "Comprar e segurar" nasce sem stop nos dois lados. Tratar isso como anomalia encheria o log de
        // aviso a cada ciclo por uma posição que está exatamente como foi aberta.
        var reconciliation = ProtectionPolicy.Reconcile(PositionDirection.Long, null, null, Tick);

        Assert.Equal(StopDivergence.None, reconciliation.Kind);
        Assert.False(reconciliation.NeedsReinstall);
    }

    [Fact]
    public void Livro_sem_stop_adota_o_que_estiver_na_corretora()
    {
        // Posição adotada depois de um reinício: o stop que já estava lá passa a ser o do livro.
        var reconciliation = ProtectionPolicy.Reconcile(PositionDirection.Short, null, 102m, Tick);

        Assert.Equal(StopDivergence.BrokerMoreProtective, reconciliation.Kind);
        Assert.Equal(102m, reconciliation.BookStop);
    }

    // ----------------------------------------------------------------- arredondamento

    [Theory]
    [InlineData(101.266, 103.333, 101.26)] // stop de compra: para baixo
    [InlineData(104.734, 103.333, 104.74)] // stop de venda: para cima
    public void Arredondamento_afasta_do_preco(decimal price, decimal reference, decimal expected)
    {
        Assert.Equal(expected, InstrumentSpec.RoundToTickAwayFrom(price, reference, Tick));
    }

    [Fact]
    public void Arredondamento_no_mini_indice_respeita_os_cinco_pontos()
    {
        // WIN anda de 5 em 5 pontos: um stop de compra em 129.703 cai para 129.700.
        Assert.Equal(129_700m, InstrumentSpec.RoundToTickAwayFrom(129_703m, 130_000m, 5m));
    }
}

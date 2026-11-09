using RoboB3.Domain.Analysis;
using RoboB3.Domain.Backtesting;
using RoboB3.Domain.MarketData;
using RoboB3.Domain.Signals;

namespace RoboB3.Domain.Tests;

/// <summary>
/// A reconstrução de um sinal anunciado no histórico. O teste que mais importa aqui é o da barra
/// anterior à publicação: se ela contar, toda fonte vira lucrativa de graça.
/// </summary>
public class SignalVerifierTests
{
    private static readonly DateOnly Pregao = new(2026, 3, 2);
    private static readonly DateTimeOffset Publicado = new(2026, 3, 2, 10, 0, 0, TimeSpan.FromHours(-3));

    private static readonly InstrumentSpec Win = new("WIN", AssetClass.Future, 1, 0.20m, true);
    private static readonly CostModel SemCusto = new(0m, 0m, 0m, 0m);

    private static Bar Barra(int hora, int minuto, decimal maxima, decimal minima, decimal fechamento) =>
        new(Pregao, minima, maxima, minima, fechamento, 100)
        {
            Time = new DateTimeOffset(2026, 3, 2, hora, minuto, 0, TimeSpan.FromHours(-3)),
        };

    private static ParsedSignal Compra(decimal entrada = 158_500m, decimal stop = 158_200m, decimal alvo = 158_900m) =>
        new("fonte-a", Publicado, "WIN", SignalDirection.Buy, entrada, stop, [alvo]);

    [Fact]
    public void Nao_usa_a_barra_que_comecou_antes_da_publicacao()
    {
        // A barra das 9h55 tocaria a entrada e o alvo, mas ela já estava em curso quando o sinal foi
        // publicado: contar essa barra é usar informação do futuro ao contrário, e transformaria em
        // acerto um sinal publicado depois de o movimento já ter acontecido.
        var barras = new[]
        {
            Barra(9, 55, 159_000m, 158_400m, 158_900m),
            Barra(10, 5, 158_800m, 158_700m, 158_750m),
            Barra(10, 10, 158_850m, 158_720m, 158_800m),
        };

        var resultado = SignalVerifier.Verify(Compra(), barras, Win, SemCusto);

        Assert.Equal(SignalResultKind.NotTriggered, resultado.Kind);
        Assert.False(resultado.Executed);
        Assert.Equal(0m, resultado.NetProfit);
    }

    [Fact]
    public void No_diario_o_sinal_so_vale_do_pregao_seguinte()
    {
        // Mesma regra do robô: decide no fechamento, executa na abertura seguinte.
        var hoje = new Bar(Pregao, 158_000m, 159_000m, 158_000m, 158_900m, 100);
        var amanha = new Bar(Pregao.AddDays(1), 158_600m, 158_700m, 158_550m, 158_650m, 100);

        var resultado = SignalVerifier.Verify(Compra(), [hoje, amanha], Win, SemCusto);

        // A barra de hoje tocaria entrada e alvo; a de amanhã nem chega à entrada.
        Assert.Equal(SignalResultKind.NotTriggered, resultado.Kind);
    }

    [Fact]
    public void Sinal_que_o_preco_nunca_alcancou_entra_na_conta_como_nao_executado()
    {
        var barras = new[] { Barra(10, 5, 159_500m, 159_000m, 159_200m) };

        var resultado = SignalVerifier.Verify(Compra(), barras, Win, SemCusto);

        Assert.Equal(SignalResultKind.NotTriggered, resultado.Kind);
        Assert.Null(resultado.EntryTime);
        Assert.Equal(0, resultado.BarsHeld);
    }

    [Fact]
    public void Alvo_atingido_paga_o_risco_vezes_a_relacao_anunciada()
    {
        var barras = new[]
        {
            Barra(10, 5, 158_600m, 158_400m, 158_550m), // toca a entrada em 158.500
            Barra(10, 10, 159_000m, 158_550m, 158_950m), // atinge o alvo em 158.900
        };

        var resultado = SignalVerifier.Verify(Compra(), barras, Win, SemCusto);

        Assert.Equal(SignalResultKind.Target, resultado.Kind);
        Assert.Equal(158_500m, resultado.EntryFill);
        Assert.Equal(158_900m, resultado.ExitFill);

        // 400 pontos a R$ 0,20 por ponto = R$ 80; o risco de 300 pontos vale R$ 60.
        Assert.Equal(80m, resultado.NetProfit);
        Assert.Equal(1.333m, resultado.RMultiple);
        Assert.False(resultado.AmbiguousBar);
    }

    [Fact]
    public void Stop_e_alvo_na_mesma_barra_contam_como_stop_e_ficam_ambiguos()
    {
        // Dentro da barra não se sabe a ordem dos preços. Contar o alvo seria a leitura otimista, e
        // faria de toda barra grande um acerto. É a mesma convenção do motor de backtest.
        var barras = new[] { Barra(10, 5, 159_000m, 158_100m, 158_500m) };

        var resultado = SignalVerifier.Verify(Compra(), barras, Win, SemCusto);

        Assert.Equal(SignalResultKind.Stop, resultado.Kind);
        Assert.True(resultado.AmbiguousBar);
        Assert.Equal(-60m, resultado.NetProfit);
        Assert.Equal(-1m, resultado.RMultiple);
    }

    [Fact]
    public void Prazo_vencido_com_a_posicao_aberta_avalia_a_preco_de_mercado()
    {
        var barras = new[]
        {
            Barra(10, 5, 158_600m, 158_400m, 158_550m),
            Barra(10, 10, 158_600m, 158_500m, 158_560m),
        };

        var resultado = SignalVerifier.Verify(
            Compra(), barras, Win, SemCusto, new SignalVerificationSettings(MaxBarsToHold: 2));

        Assert.Equal(SignalResultKind.OpenAtDeadline, resultado.Kind);
        Assert.Equal(158_560m, resultado.ExitFill);
        Assert.Equal(2, resultado.BarsHeld);

        // 60 pontos a R$ 0,20 = R$ 12.
        Assert.Equal(12m, resultado.NetProfit);
    }

    [Fact]
    public void O_prazo_de_acionamento_descarta_entrada_tardia()
    {
        var barras = new[]
        {
            Barra(10, 5, 159_500m, 159_000m, 159_200m),
            Barra(10, 10, 159_500m, 159_000m, 159_200m),
            Barra(10, 15, 158_600m, 158_400m, 158_550m), // tocaria a entrada, fora do prazo
        };

        var resultado = SignalVerifier.Verify(
            Compra(), barras, Win, SemCusto, new SignalVerificationSettings(MaxBarsToTrigger: 2));

        Assert.Equal(SignalResultKind.NotTriggered, resultado.Kind);
    }

    [Fact]
    public void O_slippage_piora_a_entrada_e_a_saida()
    {
        // Um tick de 5 pontos: compra 5 pontos acima e vende 5 pontos abaixo do preço pedido.
        var comSlippage = new CostModel(0m, 0m, 1m, 0m);
        var barras = new[]
        {
            Barra(10, 5, 158_600m, 158_400m, 158_550m),
            Barra(10, 10, 159_000m, 158_550m, 158_950m),
        };

        var resultado = SignalVerifier.Verify(Compra(), barras, Win, comSlippage);

        Assert.Equal(158_505m, resultado.EntryFill);
        Assert.Equal(158_895m, resultado.ExitFill);

        // 390 pontos em vez de 400: R$ 78 em vez de R$ 80.
        Assert.Equal(78m, resultado.NetProfit);
    }

    [Fact]
    public void As_taxas_por_contrato_saem_do_resultado()
    {
        var comTaxa = new CostModel(0m, 0m, 0m, 0.50m);
        var barras = new[]
        {
            Barra(10, 5, 158_600m, 158_400m, 158_550m),
            Barra(10, 10, 159_000m, 158_550m, 158_950m),
        };

        var resultado = SignalVerifier.Verify(Compra(), barras, Win, comTaxa);

        Assert.Equal(80m, resultado.GrossProfit);
        Assert.Equal(1m, resultado.Costs); // R$ 0,50 na entrada e R$ 0,50 na saída
        Assert.Equal(79m, resultado.NetProfit);
    }

    [Fact]
    public void Venda_ganha_quando_o_preco_cai()
    {
        var venda = new ParsedSignal("fonte-a", Publicado, "WIN", SignalDirection.Sell,
            158_500m, 158_800m, [158_100m]);
        var barras = new[]
        {
            Barra(10, 5, 158_600m, 158_400m, 158_550m),
            Barra(10, 10, 158_450m, 158_000m, 158_050m),
        };

        var resultado = SignalVerifier.Verify(venda, barras, Win, SemCusto);

        Assert.Equal(SignalResultKind.Target, resultado.Kind);
        Assert.Equal(80m, resultado.NetProfit);
    }

    [Fact]
    public void Sem_barra_nenhuma_o_sinal_fica_sem_execucao()
    {
        var resultado = SignalVerifier.Verify(Compra(), [], Win, SemCusto);

        Assert.Equal(SignalResultKind.NotTriggered, resultado.Kind);
    }

    [Fact]
    public void Reconstroi_uma_lista_de_sinais_de_uma_vez()
    {
        var barras = new[]
        {
            Barra(10, 5, 158_600m, 158_400m, 158_550m),
            Barra(10, 10, 159_000m, 158_550m, 158_950m),
        };

        var resultados = SignalVerifier.VerifyAll(
            [Compra(), Compra(entrada: 160_000m, stop: 159_700m, alvo: 160_400m)], barras, Win, SemCusto);

        Assert.Equal(2, resultados.Count);
        Assert.Equal(SignalResultKind.Target, resultados[0].Kind);
        Assert.Equal(SignalResultKind.NotTriggered, resultados[1].Kind);
    }
}

using RoboB3.Domain.Backtesting;
using RoboB3.Domain.MarketData;
using RoboB3.Domain.Risk;
using RoboB3.Domain.Trading;

namespace RoboB3.Domain.Tests;

/// <summary>
/// A reserva de gap: quem atravessa a noite não executa o stop no preço do stop, e sem isso o
/// dimensionamento autoriza uma posição cuja perda real passa do risco declarado.
/// </summary>
public class PositionSizerGapTests
{
    private static readonly RiskLimits Limites = new(2, 10, 100, 10, 100);

    private static readonly InstrumentSpec Win =
        new("WIN", AssetClass.Future, 1, 0.20m, true);

    private static readonly InstrumentSpec Petr =
        new("PETR4", AssetClass.Stock, 1, 1m, false);

    private static readonly InstrumentSpec Ivvb =
        new("IVVB11", AssetClass.Etf, 1, 1m, false);

    [Fact]
    public void Day_trade_nao_paga_reserva_de_gap()
    {
        // Posição zerada no fim do pregão não atravessa a noite: cobrar a reserva aqui reduziria o
        // tamanho por um risco que não existe.
        var comGap = PositionSizer.Size(190_000m, 100m * 5m, 100_000m, 1m, Win, Limites, holdsOvernight: true);
        var semGap = PositionSizer.Size(190_000m, 100m * 5m, 100_000m, 1m, Win, Limites, holdsOvernight: false);

        // Stop de 500 pontos a R$ 0,20 por ponto custa R$ 100 por contrato: R$ 1.000 de risco dão 10.
        Assert.True(semGap > comGap);
        Assert.Equal(10, semGap);
    }

    [Fact]
    public void No_win_overnight_a_reserva_domina_o_stop_e_reduz_o_tamanho()
    {
        // WIN a 190.000 pontos: o p90 do gap adverso (0,61%) vale 1.159 pontos, contra um stop de
        // 500 pontos. A noite comum ruim custa mais que o dobro do stop, então o tamanho tem de cair.
        var explicacao = PositionSizer.Explain(190_000m, 500m, 100_000m, 1m, Win, Limites, holdsOvernight: true);

        Assert.Contains("reserva de gap de 0,61%", explicacao.Explanation, StringComparison.Ordinal);
        Assert.Contains("já com custos e gap", explicacao.Explanation, StringComparison.Ordinal);

        // Perda por contrato: R$ 100 do stop mais R$ 231,80 da reserva. R$ 1.000 de risco dão 3, e
        // não os 10 que o stop sozinho autorizaria.
        Assert.Equal(3, explicacao.Quantity);
    }

    [Fact]
    public void A_perda_na_noite_de_p90_cabe_no_risco_autorizado()
    {
        // O que a reserva garante: com o tamanho que ela autoriza, um stop executado com o gap de p90
        // perde no máximo o risco declarado. Sem ela, perde mais — e é o defeito que ela corrige.
        const decimal preco = 190_000m;
        const decimal stop = 500m;
        const decimal patrimonio = 100_000m;
        var gapPorContrato = Win.OvernightGapReservePercent / 100m * preco * Win.Multiplier;

        var comReserva = PositionSizer.Size(preco, stop, patrimonio, 1m, Win, Limites, holdsOvernight: true);
        var semReserva = PositionSizer.Size(preco, stop, patrimonio, 1m, Win, Limites, holdsOvernight: false);
        var autorizado = patrimonio * 0.01m;

        var perdaComReserva = comReserva * ((stop * Win.Multiplier) + gapPorContrato);
        var perdaSemReserva = semReserva * ((stop * Win.Multiplier) + gapPorContrato);

        Assert.True(perdaComReserva <= autorizado, $"perda {perdaComReserva:N0} deveria caber em {autorizado:N0}");
        Assert.True(perdaSemReserva > autorizado, $"sem reserva a perda {perdaSemReserva:N0} passa de {autorizado:N0}");
    }

    [Fact]
    public void Acao_paga_mais_reserva_que_etf_e_etf_mais_que_futuro()
    {
        // A regra não é neutra entre segmentos, e a ordem vem da medição: ação p90 1,50%, ETF 1,06%,
        // WIN 0,61%. Declarar um número só para todos deixaria um dos lados desprotegido.
        Assert.Equal(1.50m, Petr.OvernightGapReservePercent);
        Assert.Equal(1.06m, Ivvb.OvernightGapReservePercent);
        Assert.Equal(0.61m, Win.OvernightGapReservePercent);

        var acao = PositionSizer.Size(40m, 1.20m, 100_000m, 1m, Petr, Limites, holdsOvernight: true);
        var etf = PositionSizer.Size(40m, 1.20m, 100_000m, 1m, Ivvb, Limites, holdsOvernight: true);

        Assert.True(acao < etf);
    }

    [Fact]
    public void Sem_stop_a_reserva_nao_entra_porque_nao_ha_perda_planejada()
    {
        // Sem stop o tamanho vem da exposição, não do risco até o stop: não há perda planejada à qual
        // somar a reserva, e inventar uma aqui seria mudar o critério de exposição por via indireta.
        var comGap = PositionSizer.Explain(40m, null, 100_000m, 1m, Petr, Limites, holdsOvernight: true);

        Assert.DoesNotContain("reserva de gap", comGap.Explanation, StringComparison.Ordinal);
        Assert.Equal(2_500, comGap.Quantity);
    }
}

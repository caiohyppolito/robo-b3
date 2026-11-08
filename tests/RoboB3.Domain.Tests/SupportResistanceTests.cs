using RoboB3.Domain.Analysis;

namespace RoboB3.Domain.Tests;

public class SupportResistanceTests
{
    private static readonly DateOnly Ontem = new(2026, 11, 5);
    private static readonly DateOnly Hoje = new(2026, 11, 6);

    /// <summary>Barra de 5 minutos no horário de Brasília informado.</summary>
    private static Bar M5(DateOnly day, int hour, int minute, decimal high, decimal low, decimal close) =>
        new(day, low, high, low, close, 100) { Time = new DateTimeOffset(day.Year, day.Month, day.Day, hour, minute, 0, TimeSpan.FromHours(-3)) };

    private static History Hist(params Bar[] bars) => new(bars, bars.Length - 1);

    [Fact]
    public void Pivo_usa_maxima_minima_e_fechamento_do_pregao_anterior()
    {
        var h = Hist(
            M5(Ontem, 10, 0, high: 120, low: 100, close: 110),
            M5(Ontem, 10, 5, high: 130, low: 105, close: 128),
            M5(Hoje, 10, 0, high: 129, low: 125, close: 127));

        var n = Indicators.PreviousSessionLevels(h)!;

        Assert.Equal(130m, n.High);
        Assert.Equal(100m, n.Low);
        Assert.Equal(128m, n.Close);          // fechamento da ÚLTIMA barra de ontem
        Assert.Equal((130m + 100m + 128m) / 3m, n.Pivot);
        Assert.Equal((2m * n.Pivot) - n.Low, n.R1);
        Assert.Equal((2m * n.Pivot) - n.High, n.S1);
    }

    [Fact]
    public void Pivo_nao_enxerga_barras_de_dois_pregoes_atras()
    {
        var retrasado = new DateOnly(2026, 11, 4);
        var h = Hist(
            M5(retrasado, 10, 0, high: 999, low: 1, close: 500),
            M5(Ontem, 10, 0, high: 120, low: 100, close: 110),
            M5(Hoje, 10, 0, high: 115, low: 108, close: 112));

        var n = Indicators.PreviousSessionLevels(h)!;

        Assert.Equal(120m, n.High);
        Assert.Equal(100m, n.Low);
    }

    [Fact]
    public void Sem_pregao_anterior_no_historico_nao_ha_nivel() =>
        Assert.Null(Indicators.PreviousSessionLevels(Hist(M5(Hoje, 10, 0, 115, 108, 112))));

    [Fact]
    public void Intervalo_de_abertura_pega_so_os_primeiros_minutos_do_dia()
    {
        var h = Hist(
            M5(Ontem, 17, 0, high: 999, low: 1, close: 500),
            M5(Hoje, 10, 0, high: 110, low: 100, close: 105),
            M5(Hoje, 10, 5, high: 112, low: 103, close: 111),
            M5(Hoje, 10, 10, high: 108, low: 104, close: 106),
            M5(Hoje, 10, 20, high: 200, low: 50, close: 150));

        var faixa = Indicators.OpeningRange(h, minutes: 15)!.Value;

        // Só as barras de 10:00, 10:05 e 10:10 entram; a de 10:20 já está fora.
        Assert.Equal(112m, faixa.High);
        Assert.Equal(100m, faixa.Low);
    }

    [Fact]
    public void Intervalo_de_abertura_nao_vale_enquanto_nao_fechou()
    {
        // Ainda dentro dos 15 minutos: a faixa pode crescer, então não existe nível para romper.
        var h = Hist(
            M5(Ontem, 17, 0, high: 999, low: 1, close: 500),
            M5(Hoje, 10, 0, high: 110, low: 100, close: 105),
            M5(Hoje, 10, 5, high: 112, low: 103, close: 111));

        Assert.Null(Indicators.OpeningRange(h, minutes: 15));
    }

    [Fact]
    public void Historico_que_comeca_no_meio_do_dia_nao_produz_intervalo_de_abertura()
    {
        // Sem a virada do dia, a barra mais antiga não é a abertura: a faixa sairia errada.
        var h = Hist(
            M5(Hoje, 14, 0, high: 110, low: 100, close: 105),
            M5(Hoje, 14, 5, high: 112, low: 103, close: 111),
            M5(Hoje, 14, 20, high: 115, low: 108, close: 112));

        Assert.Null(Indicators.OpeningRange(h, minutes: 15));
    }
}

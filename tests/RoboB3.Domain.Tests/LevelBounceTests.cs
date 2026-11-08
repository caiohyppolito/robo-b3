using RoboB3.Domain.Analysis;
using RoboB3.Domain.Strategies;

namespace RoboB3.Domain.Tests;

public class LevelBounceTests
{
    private static readonly DateOnly Ontem = new(2026, 11, 5);
    private static readonly DateOnly Hoje = new(2026, 11, 6);

    private static Bar M5(DateOnly day, int hour, int minute, decimal high, decimal low, decimal close) =>
        new(day, low, high, low, close, 100) { Time = new DateTimeOffset(day.Year, day.Month, day.Day, hour, minute, 0, TimeSpan.FromHours(-3)) };

    /// <summary>Ontem fechou entre 100 e 120: suporte 100, resistência 120.</summary>
    private static History ComNivelDeOntem(decimal fechamentoDeHoje)
    {
        var bars = new List<Bar> { M5(Ontem, 10, 0, high: 120, low: 100, close: 110) };

        // Barras de hoje das 10:00 às 13:15, de 5 em 5 minutos, só para aquecer os indicadores.
        for (var i = 0; i < 40; i++)
        {
            var minutos = i * 5;
            bars.Add(M5(Hoje, 10 + (minutos / 60), minutos % 60, high: 111, low: 109, close: 110));
        }

        bars.Add(M5(Hoje, 14, 0, high: fechamentoDeHoje, low: fechamentoDeHoje, close: fechamentoDeHoje));
        return new History(bars, bars.Count - 1);
    }

    private static LevelBounceStrategy Estrategia() =>
        new(openingMinutes: 30, targetPercent: 0.5m, stopPercent: 0.3m, tolerancePercent: 0.1m, level: 1, endHhmm: 1600);

    [Fact]
    public void No_suporte_compra_esperando_o_repique()
    {
        var sinal = Estrategia().Evaluate(ComNivelDeOntem(100m), PositionContext.None);

        Assert.Equal(PositionDirection.Long, sinal.Target);
        Assert.True(sinal.StopPrice < 100m, "o stop fica abaixo da entrada numa compra");
        Assert.True(sinal.TargetPrice > 100m, "o alvo fica acima da entrada numa compra");
    }

    [Fact]
    public void Na_resistencia_vende_esperando_a_rejeicao()
    {
        var sinal = Estrategia().Evaluate(ComNivelDeOntem(120m), PositionContext.None);

        Assert.Equal(PositionDirection.Short, sinal.Target);
        Assert.True(sinal.StopPrice > 120m, "o stop fica acima da entrada numa venda");
        Assert.True(sinal.TargetPrice < 120m, "o alvo fica abaixo da entrada numa venda");
    }

    [Fact]
    public void No_meio_do_caminho_nao_opera() =>
        Assert.Equal(PositionDirection.Flat, Estrategia().Evaluate(ComNivelDeOntem(110m), PositionContext.None).Target);

    [Fact]
    public void O_alvo_percentual_sai_do_preco_de_entrada()
    {
        var sinal = Estrategia().Evaluate(ComNivelDeOntem(100m), PositionContext.None);

        Assert.Equal(100m * 1.005m, sinal.TargetPrice);
        Assert.Equal(100m * 0.997m, sinal.StopPrice);
    }

    [Fact]
    public void Depois_do_horario_limite_nao_entra()
    {
        var tarde = new LevelBounceStrategy(30, 0.5m, 0.3m, 0.1m, level: 1, endHhmm: 1300);

        Assert.Equal(PositionDirection.Flat, tarde.Evaluate(ComNivelDeOntem(100m), PositionContext.None).Target);
    }
}

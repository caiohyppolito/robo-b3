using RoboB3.Domain.Analysis;
using RoboB3.Domain.Strategies;

namespace RoboB3.Domain.Tests;

/// <summary>
/// Rompimento com reteste contra rompimento direto, nas mesmas barras. O nível é a máxima do pregão
/// anterior (parâmetro <c>nivel=1</c>), que é o mais simples de fixar num teste: 120.
/// </summary>
public class LevelRetestTests
{
    private static readonly DateOnly Ontem = new(2026, 11, 5);
    private static readonly DateOnly Hoje = new(2026, 11, 6);

    /// <summary>Máxima do pregão anterior, e portanto o nível a romper.</summary>
    private const decimal Nivel = 120m;

    private static Bar M5(DateOnly day, int hour, int minute, decimal high, decimal low, decimal close) =>
        new(day, low, high, low, close, 100) { Time = new DateTimeOffset(day.Year, day.Month, day.Day, hour, minute, 0, TimeSpan.FromHours(-3)) };

    private static LevelBreakoutStrategy Strategy(int retestBars) =>
        new(openingMinutes: 30, stopAtr: 1m, targetR: 2m, level: 1, endHhmm: 1600, adxMin: 0m, retestBars: retestBars);

    /// <summary>
    /// Pregão anterior com máxima em 120, e hoje: 14 barras abaixo do nível, o rompimento na 15ª, três
    /// barras segurando acima e, na 19ª, a volta que toca 119 e fecha em 121 — o reteste.
    /// </summary>
    private static List<Bar> Pregao()
    {
        var bars = new List<Bar>
        {
            M5(Ontem, 10, 0, high: Nivel, low: 100, close: 110),
            M5(Ontem, 17, 0, high: 118, low: 108, close: 115),
        };

        var minute = 0;
        for (var i = 0; i < 14; i++, minute += 5)
        {
            var close = 110m + (i * 0.6m);
            bars.Add(M5(Hoje, 10 + (minute / 60), minute % 60, high: close + 0.5m, low: close - 0.5m, close: close));
        }

        void Add(decimal high, decimal low, decimal close)
        {
            bars.Add(M5(Hoje, 10 + (minute / 60), minute % 60, high, low, close));
            minute += 5;
        }

        Add(high: 123m, low: 118.5m, close: 122m);     // rompimento
        Add(high: 124m, low: 121m, close: 123m);       // segura
        Add(high: 124m, low: 121m, close: 122m);       // segura
        Add(high: 123m, low: 121m, close: 121.5m);     // segura
        Add(high: 122m, low: 119m, close: 121m);       // reteste: toca o nível e fecha acima
        return bars;
    }

    private static History At(List<Bar> bars, int fromEnd = 0) => new(bars, bars.Count - 1 - fromEnd);

    /// <summary>O stop e o alvo que as duas variantes têm de produzir, pela mesma fórmula.</summary>
    private static (decimal Stop, decimal Target) Expected(History history)
    {
        var distance = Indicators.Atr(history, 14);
        return (history.Current.Close - distance, history.Current.Close + (2m * distance));
    }

    [Fact]
    public void Rompimento_direto_entra_na_barra_do_rompimento()
    {
        var bars = Pregao();
        var naBarraDoRompimento = At(bars, fromEnd: 4);

        var signal = Strategy(retestBars: 0).Evaluate(naBarraDoRompimento, PositionContext.None);

        Assert.Equal(PositionDirection.Long, signal.Target);
        var (stop, target) = Expected(naBarraDoRompimento);
        Assert.Equal(stop, signal.StopPrice);
        Assert.Equal(target, signal.TargetPrice);
    }

    [Fact]
    public void Reteste_nao_entra_na_barra_do_rompimento()
    {
        var bars = Pregao();

        // A barra anterior ainda estava abaixo do nível: esta barra é o rompimento, não o reteste dele.
        var signal = Strategy(retestBars: 6).Evaluate(At(bars, fromEnd: 4), PositionContext.None);

        Assert.Equal(PositionDirection.Flat, signal.Target);
    }

    [Fact]
    public void Reteste_entra_quando_o_preco_volta_a_tocar_o_nivel()
    {
        var bars = Pregao();
        var naVolta = At(bars);

        var signal = Strategy(retestBars: 6).Evaluate(naVolta, PositionContext.None);

        Assert.Equal(PositionDirection.Long, signal.Target);

        // Mesmo stop e mesmo alvo do rompimento direto: a comparação entre as variantes mede o gatilho.
        var (stop, target) = Expected(naVolta);
        Assert.Equal(stop, signal.StopPrice);
        Assert.Equal(target, signal.TargetPrice);
    }

    [Fact]
    public void Rompimento_fora_da_janela_nao_e_reteste()
    {
        var bars = Pregao();

        // O rompimento está 4 barras atrás; com a janela de 2, já é história do dia.
        Assert.Equal(PositionDirection.Long, Strategy(retestBars: 6).Evaluate(At(bars), PositionContext.None).Target);
        Assert.Equal(PositionDirection.Flat, Strategy(retestBars: 2).Evaluate(At(bars), PositionContext.None).Target);
    }

    [Fact]
    public void Sem_tocar_o_nivel_nao_ha_reteste()
    {
        var bars = Pregao();

        // A mesma barra final, sem encostar no nível: segue sendo permanência acima, não reteste.
        bars[^1] = bars[^1] with { Low = 120.5m };

        Assert.Equal(PositionDirection.Flat, Strategy(retestBars: 6).Evaluate(At(bars), PositionContext.None).Target);
    }

    [Fact]
    public void Fechar_de_volta_abaixo_do_nivel_nao_e_reteste()
    {
        var bars = Pregao();

        // Tocou e fechou ABAIXO: o nível cedeu, e isso não é um rompimento sendo testado.
        bars[^1] = bars[^1] with { Close = 119m };

        Assert.Equal(PositionDirection.Flat, Strategy(retestBars: 6).Evaluate(At(bars), PositionContext.None).Target);
    }

    [Fact]
    public void Pregao_que_abre_atraves_do_nivel_e_reteste_so_se_a_abertura_estiver_na_janela()
    {
        // Dia que abre em gap acima de 120, segura o dia inteiro e, no fim, volta a tocar o nível.
        // A passagem para o lado rompido é a PRIMEIRA barra do dia: é rompimento se estiver na janela.
        var bars = new List<Bar>
        {
            M5(Ontem, 10, 0, high: Nivel, low: 100, close: 110),
            M5(Ontem, 17, 0, high: 118, low: 108, close: 115),
        };

        // Perto do nível, e não longe dele: o rompimento a favor da VWAP é condição das duas variantes,
        // e um dia inteiro bem acima do nível deixaria a VWAP acima do fechamento do reteste.
        var minute = 0;
        for (var i = 0; i < 18; i++, minute += 5)
        {
            bars.Add(M5(Hoje, 10 + (minute / 60), minute % 60, high: 121m, low: 120.2m, close: 120.5m));
        }

        bars.Add(M5(Hoje, 10 + (minute / 60), minute % 60, high: 122.5m, low: 119m, close: 122m));

        Assert.Equal(PositionDirection.Flat, Strategy(retestBars: 6).Evaluate(At(bars), PositionContext.None).Target);
        Assert.Equal(PositionDirection.Long, Strategy(retestBars: 20).Evaluate(At(bars), PositionContext.None).Target);
    }

    [Fact]
    public void As_duas_variantes_tem_chaves_diferentes_no_extrato()
    {
        Assert.Equal(StrategyKeys.LevelBreakout, Strategy(retestBars: 0).Key);
        Assert.Equal(StrategyKeys.LevelRetest, Strategy(retestBars: 6).Key);
    }
}

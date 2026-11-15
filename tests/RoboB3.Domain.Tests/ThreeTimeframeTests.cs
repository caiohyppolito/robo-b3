using RoboB3.Domain.Analysis;
using RoboB3.Domain.Strategies;

namespace RoboB3.Domain.Tests;

/// <summary>
/// Os três tempos gráficos: a montagem do M15 a partir do M5, a leitura do regime e a estratégia que usa
/// os dois. O agregador é testado primeiro e com valores à mão porque um erro ali — uma barra em formação
/// que entra, um pregão que se mistura com o outro — apareceria como vantagem no backtest.
/// </summary>
public class ThreeTimeframeTests
{
    private static readonly DateOnly Day = new(2026, 3, 2);

    /// <summary>Barras de 5 minutos a partir das 10h de Brasília, com OHLC derivado do fechamento.</summary>
    private static List<Bar> M5(int count, Func<int, decimal> close, int days = 1)
    {
        var bars = new List<Bar>();
        var index = 0;
        for (var d = 0; d < days; d++)
        {
            var date = Day.AddDays(d);
            for (var b = 0; b < count; b++)
            {
                var c = close(index);
                var open = b == 0 ? c : bars[^1].Close;
                var time = new DateTimeOffset(date.ToDateTime(new TimeOnly(10, 0)), TimeSpan.FromHours(-3)).AddMinutes(5 * b);
                bars.Add(new Bar(date, open, Math.Max(open, c) + 5, Math.Min(open, c) - 5, c, 100 + b) { Time = time });
                index++;
            }
        }

        return bars;
    }

    private static History At(List<Bar> bars) => new(bars, bars.Count - 1);

    [Fact]
    public void Tres_barras_de_cinco_minutos_viram_uma_de_quinze()
    {
        // 12 barras, 10:00 a 10:55. O intervalo das 10:45 contém a barra atual e está em formação;
        // o das 10:00 é o mais antigo e pode estar truncado. Sobram os das 10:15 e 10:30.
        var bars = M5(12, i => 130_000m + (i * 10));

        var higher = HigherTimeframe.Closed(At(bars), 15, 10);

        Assert.NotNull(higher);
        Assert.Equal(2, higher.Count);
        var last = higher.Current;
        Assert.Equal(new TimeOnly(10, 30), MarketData.B3Calendar.LocalTime(last.Time!.Value));
        Assert.Equal(bars[6].Open, last.Open);
        Assert.Equal(bars[8].Close, last.Close);
        Assert.Equal(Math.Max(bars[6].High, Math.Max(bars[7].High, bars[8].High)), last.High);
        Assert.Equal(Math.Min(bars[6].Low, Math.Min(bars[7].Low, bars[8].Low)), last.Low);
        Assert.Equal(bars[6].Volume + bars[7].Volume + bars[8].Volume, last.Volume);
    }

    [Fact]
    public void O_intervalo_em_formacao_nao_entra()
    {
        var bars = M5(12, i => 130_000m + (i * 10));

        var higher = HigherTimeframe.Closed(At(bars), 15, 10);

        // A barra atual (10:55) e as que a acompanham no intervalo das 10:45 ficam de fora: a máxima,
        // a mínima e o fechamento desse intervalo ainda vão mudar.
        Assert.Equal(bars[8].Close, higher!.Current.Close);
        Assert.DoesNotContain(higher.Current.Close, new[] { bars[9].Close, bars[10].Close, bars[11].Close });
    }

    [Fact]
    public void Um_pregao_nao_se_mistura_com_o_outro()
    {
        // Mesmo horário em dois dias cai no mesmo intervalo do relógio; só a data separa.
        var bars = M5(3, i => 130_000m + (i * 10));
        bars.AddRange(M5(5, i => 131_000m + (i * 10)).Select(b => b with { Date = Day.AddDays(1), Time = b.Time!.Value.AddDays(1) }));

        var higher = HigherTimeframe.Closed(At(bars), 15, 10);

        Assert.NotNull(higher);
        var single = Assert.Single(Enumerable.Range(0, higher.Count).Select(i => higher[i]));
        Assert.Equal(Day.AddDays(1), single.Date);
        Assert.Equal(131_000m, single.Open);
    }

    [Fact]
    public void Os_intervalos_sao_os_mesmos_contados_pelo_horario_de_Brasilia()
    {
        // O agregador conta os intervalos em minutos desde a época, sem converter fuso, porque a conversão
        // por barra visitada é o gargalo da medição. Este teste é o que sustenta essa troca: para cada barra
        // de um pregão inteiro, a fronteira do intervalo tem de ser a mesma dos dois jeitos.
        var bars = M5(108, i => 130_000m + (i * 10));
        var porBrasilia = (Func<Bar, int>)(b =>
        {
            var local = MarketData.B3Calendar.LocalTime(b.Time!.Value);
            return ((local.Hour * 60) + local.Minute) / 15;
        });

        for (var i = 20; i < bars.Count; i++)
        {
            var higher = HigherTimeframe.Closed(new History(bars, i), 15, 40);
            Assert.NotNull(higher);

            // O último intervalo fechado tem de ser o anterior ao da barra atual, pelo horário de Brasília.
            Assert.Equal(porBrasilia(bars[i]) - 1, porBrasilia(higher.Current));
        }
    }

    [Fact]
    public void Intervalo_que_nao_divide_sessenta_e_recusado()
    {
        var bars = M5(12, i => 130_000m + (i * 10));

        Assert.Throws<ArgumentOutOfRangeException>(() => HigherTimeframe.Closed(At(bars), 7, 10));
    }

    [Fact]
    public void Serie_diaria_nao_tem_tempo_maior_para_montar()
    {
        var bars = TestBars.Linear(50, 100m, 1m);

        Assert.Null(HigherTimeframe.Closed(At(bars), 15, 10));
    }

    [Fact]
    public void Historico_curto_nao_devolve_serie_pela_metade()
    {
        // Duas barras, ambas no intervalo em formação: não há nada fechado.
        var bars = M5(2, _ => 130_000m);

        Assert.Null(HigherTimeframe.Closed(At(bars), 15, 10));
    }

    [Fact]
    public void Alta_no_tempo_maior_e_regime_de_alta()
    {
        var bars = M5(60, i => 130_000m + (i * 20), days: 3);

        Assert.Equal(MarketRegime.Up, MarketRegimes.Detect(At(bars), 21, adxMin: 0));
    }

    [Fact]
    public void Baixa_no_tempo_maior_e_regime_de_baixa()
    {
        var bars = M5(60, i => 160_000m - (i * 20), days: 3);

        Assert.Equal(MarketRegime.Down, MarketRegimes.Detect(At(bars), 21, adxMin: 0));
    }

    [Fact]
    public void Preco_de_lado_nao_tem_direcao()
    {
        var bars = M5(60, _ => 130_000m, days: 3);

        Assert.Equal(MarketRegime.Sideways, MarketRegimes.Detect(At(bars), 21, adxMin: 0));
    }

    [Fact]
    public void Adx_abaixo_do_minimo_vira_lateral_mesmo_na_alta()
    {
        var bars = M5(60, i => 130_000m + (i * 20), days: 3);
        var higher = HigherTimeframe.Closed(At(bars), MarketRegimes.Minutes, MarketRegimes.LookbackBars)!;
        var adx = Indicators.Adx(higher, MarketRegimes.AdxPeriod);

        // A mesma série que é alta sem o filtro vira lateral com o mínimo acima do ADX dela.
        // O limiar sai do ADX medido, e não de um número grande: alta sintética sem nenhum recuo
        // marca ADX 100, e foi essa suposição que a primeira versão deste teste errou.
        Assert.Equal(MarketRegime.Up, MarketRegimes.Detect(At(bars), 21, adxMin: 0));
        Assert.Equal(MarketRegime.Sideways, MarketRegimes.Detect(At(bars), 21, adxMin: adx + 1m));
    }

    [Fact]
    public void O_regime_da_mesma_barra_nao_depende_de_quanto_historico_veio_antes()
    {
        // A janela do tempo maior é fixa de propósito, e isto é o que essa escolha compra: o backtest
        // fora da amostra e o robô ao vivo olham a mesma barra e leem o mesmo regime, mesmo tendo
        // carregado quantidades diferentes de histórico. Sem janela fixa, a EMA do M15 seria semeada em
        // pontos diferentes e os dois discordariam.
        var completo = M5(60, i => 130_000m + (i * 20), days: 7);
        var recortado = completo.Skip(2 * 60).ToList();

        var longo = HigherTimeframe.Closed(At(completo), MarketRegimes.Minutes, MarketRegimes.LookbackBars)!;
        var curto = HigherTimeframe.Closed(At(recortado), MarketRegimes.Minutes, MarketRegimes.LookbackBars)!;

        Assert.Equal(longo.Count, curto.Count);
        Assert.Equal(Indicators.Ema(longo, 21), Indicators.Ema(curto, 21));
        Assert.Equal(Indicators.Adx(longo, MarketRegimes.AdxPeriod), Indicators.Adx(curto, MarketRegimes.AdxPeriod));
        Assert.Equal(MarketRegimes.Detect(At(completo), 21, 20m), MarketRegimes.Detect(At(recortado), 21, 20m));
    }

    [Fact]
    public void Sem_tempo_maior_suficiente_o_regime_e_desconhecido()
    {
        var bars = M5(12, i => 130_000m + (i * 10));

        Assert.Null(MarketRegimes.Detect(At(bars), 21, adxMin: 0));
    }

    // ------------------------------------------------------------------ a estratégia

    private static RegimePullbackStrategy Strategy(decimal adxMin = 0m, int setupBars = 2) =>
        new(setupBars, emaPeriod: 21, adxMin: adxMin, offsetAtr: 0m, targetR: 2m, endHhmm: 1600);

    /// <summary>Alta no tempo maior com uma correção de duas barras no fim, dentro do intervalo em formação.</summary>
    private static List<Bar> UpTrendWithPullback()
    {
        var bars = M5(60, i => 130_000m + (i * 20), days: 3);
        var last = bars.Count - 1;
        bars[last - 1] = bars[last - 1] with { Open = 133_540m, High = 133_540m, Low = 133_400m, Close = 133_450m };
        bars[last] = bars[last] with { Open = 133_450m, High = 133_500m, Low = 133_300m, Close = 133_350m };
        return bars;
    }

    [Fact]
    public void Correcao_na_alta_arma_compra_acima_da_maxima()
    {
        var bars = UpTrendWithPullback();

        var signal = Strategy().Evaluate(At(bars), PositionContext.None);

        Assert.Equal(PositionDirection.Long, signal.Target);
        Assert.Equal(bars[^1].High, signal.EntryStop);
        Assert.Equal(Math.Min(bars[^1].Low, bars[^2].Low), signal.StopPrice);
        Assert.Equal(signal.EntryStop + (2m * (signal.EntryStop - signal.StopPrice)), signal.TargetPrice);
    }

    [Fact]
    public void A_mesma_correcao_em_regime_lateral_nao_arma_nada()
    {
        var bars = UpTrendWithPullback();

        // Mesmas barras, mesma correção: só o regime muda, e sem regime não há entrada.
        var higher = HigherTimeframe.Closed(At(bars), MarketRegimes.Minutes, MarketRegimes.LookbackBars)!;
        var acimaDoAdx = Indicators.Adx(higher, MarketRegimes.AdxPeriod) + 1m;

        Assert.Equal(PositionDirection.Long, Strategy(adxMin: 0m).Evaluate(At(bars), PositionContext.None).Target);
        Assert.Equal(PositionDirection.Flat, Strategy(adxMin: acimaDoAdx).Evaluate(At(bars), PositionContext.None).Target);
    }

    [Fact]
    public void Sem_correcao_a_alta_sozinha_nao_arma_nada()
    {
        var bars = M5(60, i => 130_000m + (i * 20), days: 3);

        Assert.Equal(PositionDirection.Flat, Strategy().Evaluate(At(bars), PositionContext.None).Target);
    }

    [Fact]
    public void Regime_contra_a_posicao_encerra()
    {
        var bars = M5(60, i => 160_000m - (i * 20), days: 3);
        var comprado = new PositionContext(PositionDirection.Long, 150_000m, 10);

        var signal = Strategy().Evaluate(At(bars), comprado);

        Assert.Equal(PositionDirection.Flat, signal.Target);
    }

    [Fact]
    public void Regime_desconhecido_mantem_a_posicao_em_vez_de_decidir_no_escuro()
    {
        var bars = M5(12, i => 130_000m + (i * 10));
        var comprado = new PositionContext(PositionDirection.Long, 130_000m, 3);

        var signal = Strategy().Evaluate(At(bars), comprado);

        Assert.Equal(PositionDirection.Long, signal.Target);
    }

    [Fact]
    public void Fora_da_janela_de_horario_nao_entra()
    {
        var bars = UpTrendWithPullback();
        var tarde = bars.Select(b => b with { Time = b.Time!.Value.AddHours(7) }).ToList();

        Assert.Equal(PositionDirection.Flat, Strategy().Evaluate(At(tarde), PositionContext.None).Target);
    }

    // ------------------------------------------------- o toque no nível restrito ao regime lateral

    private static LevelBounceStrategy Bounce(bool sidewaysOnly) =>
        new(openingMinutes: 30, targetPercent: 0.5m, stopPercent: 0.3m, tolerancePercent: 0.1m,
            level: 1, endHhmm: 1600, sidewaysOnly: sidewaysOnly);

    [Fact]
    public void Toque_no_nivel_em_regime_lateral_entra()
    {
        // Preço parado: regime lateral, e o fechamento encostado na mínima de ontem.
        var bars = M5(60, _ => 130_000m, days: 3);

        Assert.Equal(MarketRegime.Sideways, MarketRegimes.Detect(At(bars), 21, adxMin: 20m));
        Assert.Equal(PositionDirection.Long, Bounce(sidewaysOnly: true).Evaluate(At(bars), PositionContext.None).Target);
    }

    [Fact]
    public void O_mesmo_toque_em_tendencia_nao_entra_na_variante_restrita()
    {
        // Alta: o fechamento está acima da máxima de ontem, que é a resistência — o toque existe, e a
        // estratégia original vende nele. Restrita ao lateral, ela fica de fora, que é a hipótese.
        var bars = M5(60, i => 130_000m + (i * 20), days: 3);

        Assert.Equal(MarketRegime.Up, MarketRegimes.Detect(At(bars), 21, adxMin: 20m));
        Assert.Equal(PositionDirection.Short, Bounce(sidewaysOnly: false).Evaluate(At(bars), PositionContext.None).Target);
        Assert.Equal(PositionDirection.Flat, Bounce(sidewaysOnly: true).Evaluate(At(bars), PositionContext.None).Target);
    }

    [Fact]
    public void Regime_desconhecido_tambem_fica_de_fora_na_variante_restrita()
    {
        // Histórico curto: não existe "lateral por falta de dado".
        var bars = M5(12, _ => 130_000m);

        Assert.Null(MarketRegimes.Detect(At(bars), 21, adxMin: 20m));
        Assert.Equal(PositionDirection.Flat, Bounce(sidewaysOnly: true).Evaluate(At(bars), PositionContext.None).Target);
    }

    [Fact]
    public void As_duas_variantes_do_toque_tem_chaves_diferentes_no_extrato()
    {
        Assert.Equal(StrategyKeys.LevelBounce, Bounce(sidewaysOnly: false).Key);
        Assert.Equal(StrategyKeys.LevelBounceSideways, Bounce(sidewaysOnly: true).Key);
    }
}

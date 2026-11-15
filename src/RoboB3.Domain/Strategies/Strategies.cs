using RoboB3.Domain.Analysis;

namespace RoboB3.Domain.Strategies;

/// <summary>Referência: compra no início e segura até o fim.</summary>
public sealed class BuyAndHoldStrategy : IStrategy
{
    public string Key => StrategyKeys.BuyAndHold;

    public int WarmupBars => 1;

    public StrategySignal Evaluate(History history, PositionContext position) => new(PositionDirection.Long);
}

/// <summary>
/// Seguidor de tendência: entra no cruzamento da média rápida sobre a lenta (vendido em futuros no cruzamento
/// para baixo) e segura enquanto a tendência durar. Stop móvel a N ATRs do fechamento.
/// </summary>
public sealed class SmaCrossStrategy(int fast, int slow, decimal atrStop, decimal adxMin = 0) : IStrategy
{
    private const int AtrPeriod = 14;
    private const int AdxPeriod = 14;

    public string Key => StrategyKeys.SmaCross;

    public int WarmupBars => Math.Max(slow + 1, adxMin > 0 ? (AdxPeriod * 2) + 1 : AtrPeriod + 1);

    public StrategySignal Evaluate(History history, PositionContext position)
    {
        var trend = Trend(history, offset: 0);
        var stopDistance = Indicators.Atr(history, AtrPeriod) * atrStop;
        var close = history.Current.Close;

        if (position.Direction == PositionDirection.Flat)
        {
            // Só entra no cruzamento: depois de um stop, espera o próximo sinal em vez de reentrar.
            var crossed = trend != PositionDirection.Flat && Trend(history, offset: 1) != trend;
            var trending = adxMin <= 0 || Indicators.Adx(history, AdxPeriod) >= adxMin;
            return crossed && trending ? new StrategySignal(trend, close - ((int)trend * stopDistance)) : StrategySignal.Flat;
        }

        return trend == PositionDirection.Flat
            ? StrategySignal.Flat
            : new StrategySignal(trend, close - ((int)trend * stopDistance));
    }

    private PositionDirection Trend(History history, int offset)
    {
        var fastMa = Indicators.Sma(history, fast, offset);
        var slowMa = Indicators.Sma(history, slow, offset);
        return fastMa > slowMa ? PositionDirection.Long : fastMa < slowMa ? PositionDirection.Short : PositionDirection.Flat;
    }
}

/// <summary>
/// Rompimento de canal (Donchian): entra quando o preço rompe a máxima/mínima de N dias
/// e sai no rompimento contrário de um canal mais curto.
/// </summary>
public sealed class DonchianBreakoutStrategy(int entryPeriod, int exitPeriod, decimal atrStop, decimal adxMin = 0) : IStrategy
{
    private const int AtrPeriod = 20;
    private const int AdxPeriod = 14;

    public string Key => StrategyKeys.DonchianBreakout;

    public int WarmupBars => Math.Max(Math.Max(Math.Max(entryPeriod, exitPeriod), AtrPeriod) + 1, adxMin > 0 ? (AdxPeriod * 2) + 1 : 0);

    public StrategySignal Evaluate(History history, PositionContext position)
    {
        var bar = history.Current;
        var atr = Indicators.Atr(history, AtrPeriod);

        if (position.Direction == PositionDirection.Long && bar.Close < Indicators.LowestLow(history, exitPeriod))
        {
            return StrategySignal.Flat;
        }

        if (position.Direction == PositionDirection.Short && bar.Close > Indicators.HighestHigh(history, exitPeriod))
        {
            return StrategySignal.Flat;
        }

        if (position.Direction != PositionDirection.Flat)
        {
            return new StrategySignal(position.Direction);
        }

        // Filtro de regime: só rompe com tendência definida (ADX), quando ligado.
        if (adxMin > 0 && Indicators.Adx(history, AdxPeriod) < adxMin)
        {
            return StrategySignal.Flat;
        }

        if (bar.Close > Indicators.HighestHigh(history, entryPeriod))
        {
            return new StrategySignal(PositionDirection.Long, bar.Close - (atr * atrStop));
        }

        if (bar.Close < Indicators.LowestLow(history, entryPeriod))
        {
            return new StrategySignal(PositionDirection.Short, bar.Close + (atr * atrStop));
        }

        return StrategySignal.Flat;
    }
}

/// <summary>
/// Reversão à média em tendência de alta: compra quedas fortes (RSI curto muito baixo)
/// com o preço acima da média longa; sai quando o fechamento volta acima da média curta.
/// </summary>
public sealed class RsiMeanReversionStrategy(int rsiPeriod, decimal entryLevel, int trendPeriod, int maxBars) : IStrategy
{
    private const int ExitMaPeriod = 5;
    private const int AtrPeriod = 14;
    private const decimal StopAtr = 3m;

    public string Key => StrategyKeys.RsiMeanReversion;

    public int WarmupBars => Math.Max(trendPeriod, AtrPeriod + 1);

    public StrategySignal Evaluate(History history, PositionContext position)
    {
        var close = history.Current.Close;

        if (position.Direction == PositionDirection.Long)
        {
            var exit = close > Indicators.Sma(history, ExitMaPeriod) || position.BarsHeld >= maxBars;
            return exit ? StrategySignal.Flat : new StrategySignal(PositionDirection.Long);
        }

        var inUptrend = close > Indicators.Sma(history, trendPeriod);
        if (inUptrend && Indicators.Rsi(history, rsiPeriod) < entryLevel)
        {
            return new StrategySignal(PositionDirection.Long, close - (Indicators.Atr(history, AtrPeriod) * StopAtr));
        }

        return StrategySignal.Flat;
    }
}

/// <summary>
/// Intradiário (pensado para WIN em 5 minutos). Hipótese: o cruzamento de uma média curta sobre uma longa,
/// confirmado pelo preço do lado certo da VWAP do dia, marca o início de um movimento que paga um alvo
/// maior que o stop. Regras: compra quando a EMA rápida cruza para cima da SMA lenta na barra fechada e o
/// fechamento está acima da VWAP; venda no espelho. Stop e alvo fixos em pontos; só entra dentro da
/// janela de horário; a posição sai pelo stop, pelo alvo ou no encerramento do day trade.
/// Ideia adaptada do projeto FinSense (MIT); implementação própria.
/// </summary>
public sealed class EmaVwapStrategy(int fast, int slow, decimal stopPoints, decimal targetPoints, int startHhmm, int endHhmm) : IStrategy
{
    public string Key => StrategyKeys.EmaVwap;

    public int WarmupBars => slow + 2;

    public StrategySignal Evaluate(History history, PositionContext position)
    {
        if (position.Direction != PositionDirection.Flat)
        {
            return new StrategySignal(position.Direction);
        }

        var bar = history.Current;
        if (bar.Time is not { } time || Indicators.SessionVwap(history) is not { } vwap)
        {
            return StrategySignal.Flat;
        }

        var local = MarketData.B3Calendar.LocalTime(time);
        var hhmm = (local.Hour * 100) + local.Minute;
        if (hhmm < startHhmm || hhmm > endHhmm)
        {
            return StrategySignal.Flat;
        }

        var fastNow = Indicators.Ema(history, fast);
        var slowNow = Indicators.Sma(history, slow);
        var fastBefore = Indicators.Ema(history, fast, offset: 1);
        var slowBefore = Indicators.Sma(history, slow, offset: 1);
        var close = bar.Close;

        if (fastBefore <= slowBefore && fastNow > slowNow && close > vwap)
        {
            return new StrategySignal(PositionDirection.Long, close - stopPoints, close + targetPoints);
        }

        if (fastBefore >= slowBefore && fastNow < slowNow && close < vwap)
        {
            return new StrategySignal(PositionDirection.Short, close + stopPoints, close - targetPoints);
        }

        return StrategySignal.Flat;
    }
}

/// <summary>
/// Pullback de Dunnigan (ideia registrada a partir do NewRobot; reimplementada, sem código copiado):
/// numa tendência (fechamento acima da média de <paramref name="trendPeriod"/>), uma sequência de pelo menos
/// <paramref name="setupBars"/> barras com máximas e mínimas menores é a correção. Compra com STOP DE ENTRADA
/// um pouco acima da máxima da última barra: só entra se o preço retomar a alta na barra seguinte.
/// Stop abaixo da mínima da correção; alvo em múltiplos do risco. Espelhado para venda.
/// Não aumenta a posição contra o preço (o original permitia; aqui é proibido).
/// </summary>
public sealed class DunniganPullbackStrategy(int setupBars, int trendPeriod, decimal offsetAtr, decimal targetR) : IStrategy
{
    public string Key => StrategyKeys.Dunnigan;

    public int WarmupBars => Math.Max(trendPeriod, setupBars + 15) + 1;

    public StrategySignal Evaluate(History history, PositionContext position)
    {
        if (position.Direction != PositionDirection.Flat)
        {
            // Sai pela corretora (stop/alvo) ou quando a tendência que justificou a entrada acaba.
            var trend = Indicators.Sma(history, trendPeriod);
            var broken = position.Direction == PositionDirection.Long ? history.Current.Close < trend : history.Current.Close > trend;
            return broken ? StrategySignal.Flat : new StrategySignal(position.Direction);
        }

        var sma = Indicators.Sma(history, trendPeriod);
        var offset = Indicators.Atr(history, 14) * offsetAtr;
        var close = history.Current.Close;

        if (close > sma && PriceAction.IsSequence(history, setupBars, down: true))
        {
            var entry = history.Current.High + offset;
            var stop = PriceAction.Extreme(history, setupBars, low: true) - offset;
            var risk = entry - stop;
            return risk > 0 ? new StrategySignal(PositionDirection.Long, stop, entry + (risk * targetR), entry) : StrategySignal.Flat;
        }

        if (close < sma && PriceAction.IsSequence(history, setupBars, down: false))
        {
            var entry = history.Current.Low - offset;
            var stop = PriceAction.Extreme(history, setupBars, low: false) + offset;
            var risk = stop - entry;
            return risk > 0 ? new StrategySignal(PositionDirection.Short, stop, entry - (risk * targetR), entry) : StrategySignal.Flat;
        }

        return StrategySignal.Flat;
    }

}

/// <summary>
/// Rompimento de suporte e resistência do dia, para intradiário.
/// A resistência (e o suporte espelhado) vem de uma das três referências clássicas, escolhida no parâmetro
/// <c>nivel</c>: a borda do intervalo de abertura, a máxima/mínima do pregão anterior, ou R1/S1 do pivô.
/// Entra só no ROMPIMENTO — a barra anterior ainda estava abaixo da resistência —, e só a favor da VWAP do dia,
/// para não comprar repique dentro de um dia vendedor. Stop em múltiplos de ATR e alvo em múltiplos do stop.
/// </summary>
public sealed class LevelBreakoutStrategy(
    int openingMinutes,
    decimal stopAtr,
    decimal targetR,
    int level,
    int endHhmm,
    decimal adxMin,
    int retestBars = 0) : IStrategy
{
    private const int AtrPeriod = 14;
    private const int AdxPeriod = 14;

    /// <summary>
    /// A chave sai do parâmetro, e não de uma segunda classe: as duas variantes são a MESMA regra com
    /// gatilhos diferentes, e separá-las em dois arquivos criaria duas regras que divergem no primeiro
    /// ajuste. Derivar a chave aqui também garante que o extrato de uma simulação nunca diga
    /// "rompimento" quando o que rodou foi o reteste.
    /// </summary>
    public string Key => retestBars > 0 ? StrategyKeys.LevelRetest : StrategyKeys.LevelBreakout;

    public int WarmupBars => Math.Max((AdxPeriod * 2) + 2, retestBars + 2);

    public StrategySignal Evaluate(History history, PositionContext position)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(position);
        if (position.Direction != PositionDirection.Flat)
        {
            return new StrategySignal(position.Direction);
        }

        var bar = history.Current;
        if (bar.Time is not { } time || Indicators.SessionVwap(history) is not { } vwap)
        {
            return StrategySignal.Flat;
        }

        var local = MarketData.B3Calendar.LocalTime(time);
        if ((local.Hour * 100) + local.Minute > endHhmm)
        {
            return StrategySignal.Flat;
        }

        var (resistance, support) = Levels(history);
        if (resistance is null || support is null)
        {
            return StrategySignal.Flat;
        }

        // Fora de tendência o rompimento vira ruído: o preço fura o nível e volta.
        if (adxMin > 0 && Indicators.Adx(history, AdxPeriod) < adxMin)
        {
            return StrategySignal.Flat;
        }

        var atr = Indicators.Atr(history, AtrPeriod);
        if (atr <= 0)
        {
            return StrategySignal.Flat;
        }

        var stopDistance = stopAtr * atr;
        var close = bar.Close;
        var before = history[1].Close;

        // Rompimento, não permanência: a barra anterior tinha de estar do outro lado do nível.
        // Com reteste, o gatilho é outro: o rompimento já aconteceu e o preço voltou a tocar o nível.
        var bought = retestBars > 0 ? IsRetest(history, resistance.Value, up: true) : close > resistance && before <= resistance;
        var sold = retestBars > 0 ? IsRetest(history, support.Value, up: false) : close < support && before >= support;

        if (bought && close > vwap)
        {
            return new StrategySignal(PositionDirection.Long, close - stopDistance, close + (targetR * stopDistance));
        }

        if (sold && close < vwap)
        {
            return new StrategySignal(PositionDirection.Short, close + stopDistance, close - (targetR * stopDistance));
        }

        return StrategySignal.Flat;
    }

    /// <summary>
    /// Reteste: o preço já estava do lado rompido, voltou a <b>tocar</b> o nível e fechou do lado rompido
    /// de novo. São três condições, e cada uma existe por um motivo:
    ///
    /// <para>1. A barra atual tocou o nível (a mínima alcançou, na compra) e fechou acima dele. Tocar é
    /// sem tolerância: tolerância seria um parâmetro a mais para a grade escolher, e a grade já escolhe
    /// seis.</para>
    ///
    /// <para>2. A barra <b>anterior</b> já estava do lado rompido. Sem isso, a barra atual não é o reteste
    /// — é o próprio rompimento, que é a outra variante.</para>
    ///
    /// <para>3. A passagem de um lado para o outro — o rompimento — aconteceu dentro das últimas
    /// <c>retestBars</c> barras. Fora da janela, o nível já é história do dia e não um rompimento recente
    /// sendo testado.</para>
    ///
    /// <para>Quando o pregão <b>abre através do nível</b>, a passagem é a primeira barra do dia, e ela
    /// conta como rompimento se estiver dentro da janela: é o caso clássico de abrir em gap e voltar para
    /// testar a máxima de ontem. Se a abertura ficou fora da janela, não há reteste — e é isso que separa
    /// "testando um rompimento recente" de "encostando num nível qualquer".</para>
    ///
    /// <para>O stop e o alvo continuam saindo da mesma fórmula do rompimento direto, de propósito: a
    /// comparação entre as duas variantes tem de medir o <b>gatilho</b>, não um stop diferente disfarçado
    /// de gatilho diferente.</para>
    /// </summary>
    private bool IsRetest(History h, decimal level, bool up)
    {
        var bar = h[0];
        var touched = up ? bar.Low <= level && bar.Close > level : bar.High >= level && bar.Close < level;
        if (!touched || h.Count < 3)
        {
            return false;
        }

        var beyond = (Func<Bar, bool>)(b => up ? b.Close > level : b.Close < level);
        if (!beyond(h[1]))
        {
            return false;
        }

        for (var i = 1; i <= retestBars && i + 1 < h.Count; i++)
        {
            // Avançar só acontece quando h[i + 1] está do lado rompido, então h[i] também está:
            // a primeira barra que NÃO está é a passagem, e é ela que se procura.
            if (!beyond(h[i + 1]))
            {
                return true;
            }
        }

        return false;
    }

    private (decimal? Resistance, decimal? Support) Levels(History history)
    {
        if (level == 0)
        {
            return Indicators.OpeningRange(history, openingMinutes) is { } range ? (range.High, range.Low) : (null, null);
        }

        if (Indicators.PreviousSessionLevels(history) is not { } previous)
        {
            return (null, null);
        }

        return level == 1 ? (previous.High, previous.Low) : (previous.R1, previous.S1);
    }
}

/// <summary>
/// Toque no suporte e na resistência, para intradiário: compra quando o preço chega ao suporte esperando o
/// repique, vende quando chega à resistência. É o espelho do rompimento — aposta que o nível segura, não que cede.
/// Stop e alvo em PERCENTUAL do preço de entrada, para o alvo ser pedido direto ("saio com 5%").
/// </summary>
public sealed class LevelBounceStrategy(
    int openingMinutes,
    decimal targetPercent,
    decimal stopPercent,
    decimal tolerancePercent,
    int level,
    int endHhmm,
    bool sidewaysOnly = false) : IStrategy
{
    /// <summary>
    /// Definição de lateral usada pela variante restrita: a da seção 4 da pesquisa, com o ADX de 20 que
    /// está lá. São constantes, e não parâmetros, de propósito — a grade já escolhe cinco coisas, e cada
    /// dimensão a mais é escolha a descontar no PBO. Quem quiser medir outro limiar muda aqui e remede.
    /// </summary>
    private const int SidewaysEmaPeriod = 21;

    private const decimal SidewaysAdxMin = 20m;

    public string Key => sidewaysOnly ? StrategyKeys.LevelBounceSideways : StrategyKeys.LevelBounce;

    public int WarmupBars => sidewaysOnly ? MarketRegimes.LookbackBars + 30 : 30;

    public StrategySignal Evaluate(History history, PositionContext position)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(position);
        if (position.Direction != PositionDirection.Flat)
        {
            return new StrategySignal(position.Direction);
        }

        var bar = history.Current;
        if (bar.Time is not { } time)
        {
            return StrategySignal.Flat;
        }

        // Repique só faz sentido onde o nível segura. Regime desconhecido também fica de fora: não existe
        // "lateral por falta de dado".
        if (sidewaysOnly && MarketRegimes.Detect(history, SidewaysEmaPeriod, SidewaysAdxMin) != MarketRegime.Sideways)
        {
            return StrategySignal.Flat;
        }

        var local = MarketData.B3Calendar.LocalTime(time);
        if ((local.Hour * 100) + local.Minute > endHhmm)
        {
            return StrategySignal.Flat;
        }

        var (resistance, support) = Levels(history);
        if (resistance is null || support is null)
        {
            return StrategySignal.Flat;
        }

        var close = bar.Close;
        var tolerance = tolerancePercent / 100m;

        // Chegou ao suporte: compra esperando o repique.
        if (close <= support.Value * (1m + tolerance))
        {
            return new StrategySignal(
                PositionDirection.Long,
                close * (1m - (stopPercent / 100m)),
                close * (1m + (targetPercent / 100m)));
        }

        // Chegou à resistência: vende esperando a rejeição.
        if (close >= resistance.Value * (1m - tolerance))
        {
            return new StrategySignal(
                PositionDirection.Short,
                close * (1m + (stopPercent / 100m)),
                close * (1m - (targetPercent / 100m)));
        }

        return StrategySignal.Flat;
    }

    private (decimal? Resistance, decimal? Support) Levels(History history)
    {
        if (level == 0)
        {
            return Indicators.OpeningRange(history, openingMinutes) is { } range ? (range.High, range.Low) : (null, null);
        }

        if (Indicators.PreviousSessionLevels(history) is not { } previous)
        {
            return (null, null);
        }

        return level == 1 ? (previous.High, previous.Low) : (previous.R1, previous.S1);
    }
}

/// <summary>
/// Três tempos gráficos com papéis distintos, a hipótese da seção 4 de <c>docs/PESQUISA_WIN_WDO.md</c>:
/// o <b>M15 dá o regime</b>, o <b>M5 forma a correção</b> e o <b>stop de entrada dispara</b> na retomada.
///
/// <para><b>O que esta estratégia testa, exatamente.</b> Ela é o <see cref="DunniganPullbackStrategy"/> com
/// uma única troca: a tendência deixa de ser a média do próprio M5 e passa a ser o regime do M15
/// (<see cref="MarketRegimes"/>). Correção, stop de entrada, stop inicial e alvo são os mesmos, calculados
/// pelos mesmos ajudantes (<see cref="PriceAction"/>). Assim a comparação entre as duas mede <b>a hipótese</b>
/// — contexto de tempo maior vale algo? —, e não duas implementações diferentes da mesma ideia.</para>
///
/// <para><b>O M1 não está aqui, e isso é deliberado.</b> O desenho original pedia o gatilho no M1. O que o
/// gatilho do M1 compra é menos atraso entre a retomada e a entrada, e o <b>stop de entrada já compra isso</b>:
/// a ordem fica armada acima da máxima e executa no instante em que o preço toca, não no fechamento da barra
/// seguinte. A diferença que sobra para o M1 é o atraso de <i>armar</i> a ordem. Medir a versão M1 exige
/// histórico de M1 que o banco ainda não tem com profundidade para separar dentro e fora da amostra.</para>
///
/// <para><b>Nada disto é evidência de vantagem.</b> O regime sai do mesmo preço que a correção; é a mesma
/// informação em outra escala. A estratégia existe para ser medida contra a versão sem o regime, nos mesmos
/// dados, fora da amostra — e para ser descartada se não passar.</para>
/// </summary>
public sealed class RegimePullbackStrategy(
    int setupBars,
    int emaPeriod,
    decimal adxMin,
    decimal offsetAtr,
    decimal targetR,
    int endHhmm) : IStrategy
{
    private const int AtrPeriod = 14;

    public string Key => StrategyKeys.RegimePullback;

    /// <summary>
    /// O mínimo, contado como se as barras recebidas já fossem do tempo maior.
    ///
    /// <para>Num tempo menor são necessárias mais barras — M5 precisa de três por intervalo de M15 —, e
    /// essas primeiras barras simplesmente não geram sinal: <see cref="MarketRegimes.Detect"/> devolve
    /// "não sei" e a estratégia fica de fora. Pedir aqui o pior caso (M1, 1.200 barras) seria obrigar todo
    /// histórico curto a ser rejeitado pelo motor por causa de um aquecimento que a própria estratégia já
    /// sabe esperar.</para>
    /// </summary>
    public int WarmupBars => MarketRegimes.LookbackBars + AtrPeriod + setupBars + 2;

    public StrategySignal Evaluate(History history, PositionContext position)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(position);
        var regime = MarketRegimes.Detect(history, emaPeriod, adxMin);

        if (position.Direction != PositionDirection.Flat)
        {
            // Saída pelo regime, não por indicador novo: a posição existe porque o M15 apontava para um lado.
            // Regime desconhecido mantém a posição — o stop na corretora é que protege, e sair por falta de
            // informação seria decidir no escuro.
            var against = position.Direction == PositionDirection.Long
                ? regime is MarketRegime.Down
                : regime is MarketRegime.Up;
            return against ? StrategySignal.Flat : new StrategySignal(position.Direction);
        }

        if (regime is null || regime == MarketRegime.Sideways)
        {
            return StrategySignal.Flat;
        }

        if (history.Current.Time is not { } time)
        {
            return StrategySignal.Flat;
        }

        var local = MarketData.B3Calendar.LocalTime(time);
        if ((local.Hour * 100) + local.Minute > endHhmm)
        {
            return StrategySignal.Flat;
        }

        if (!history.Has(Math.Max(AtrPeriod + 1, setupBars + 1)))
        {
            return StrategySignal.Flat;
        }

        var offset = Indicators.Atr(history, AtrPeriod) * offsetAtr;

        if (regime == MarketRegime.Up && PriceAction.IsSequence(history, setupBars, down: true))
        {
            var entry = history.Current.High + offset;
            var stop = PriceAction.Extreme(history, setupBars, low: true) - offset;
            var risk = entry - stop;
            return risk > 0 ? new StrategySignal(PositionDirection.Long, stop, entry + (risk * targetR), entry) : StrategySignal.Flat;
        }

        if (regime == MarketRegime.Down && PriceAction.IsSequence(history, setupBars, down: false))
        {
            var entry = history.Current.Low - offset;
            var stop = PriceAction.Extreme(history, setupBars, low: false) + offset;
            var risk = stop - entry;
            return risk > 0 ? new StrategySignal(PositionDirection.Short, stop, entry - (risk * targetR), entry) : StrategySignal.Flat;
        }

        return StrategySignal.Flat;
    }
}

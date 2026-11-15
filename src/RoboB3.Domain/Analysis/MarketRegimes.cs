namespace RoboB3.Domain.Analysis;

/// <summary>Contexto do tempo gráfico maior: a favor de quem o preço está andando, ou de ninguém.</summary>
public enum MarketRegime
{
    Down = -1,
    Sideways = 0,
    Up = 1,
}

/// <summary>
/// Lê o regime do tempo gráfico maior (M15, por padrão) a partir das barras do tempo menor.
///
/// <para><b>Definição, fixada antes de medir</b> (seção 4 de <c>docs/PESQUISA_WIN_WDO.md</c>):
/// <b>alta</b> é fechamento acima da EMA e EMA acima da que estava <see cref="RiseBars"/> intervalos atrás;
/// <b>baixa</b> é o espelho; <b>lateral</b> é o resto, e também tudo abaixo do ADX mínimo. A comparação da
/// EMA com ela mesma três intervalos atrás é uma escolha, não a única leitura possível de "subindo": fica
/// escrita aqui para que o número medido tenha definição, em vez de a definição seguir o número.</para>
///
/// <para><b>O aviso que vai junto.</b> EMA e ADX do M15 e a VWAP do dia saem todos do <b>mesmo preço</b>.
/// Três indicadores concordando não são três confirmações independentes — é a mesma informação três vezes.
/// Este filtro não é evidência de nada; é hipótese a medir contra a versão sem ele.</para>
/// </summary>
public static class MarketRegimes
{
    /// <summary>Tempo gráfico do contexto, em minutos.</summary>
    public const int Minutes = 15;

    /// <summary>Intervalos de M15 agregados. Fixo para o regime não depender de quanto histórico veio antes.</summary>
    public const int LookbackBars = 80;

    /// <summary>Quantos intervalos atrás a EMA é comparada com ela mesma para dizer que está subindo.</summary>
    public const int RiseBars = 3;

    public const int AdxPeriod = 14;

    /// <summary>
    /// Regime do tempo maior, ou nulo quando não há barras fechadas suficientes para afirmar qualquer coisa
    /// (começo do histórico, série diária, ou pregão curto demais). Nulo significa <b>não sei</b>, e quem
    /// chama fica de fora — não existe "lateral por falta de dado".
    /// </summary>
    /// <param name="history">Barras do tempo menor, de onde o tempo maior é montado.</param>
    /// <param name="emaPeriod">Período da EMA no tempo maior.</param>
    /// <param name="adxMin">ADX mínimo no tempo maior para o regime ser direcional. Zero desliga o filtro.</param>
    public static MarketRegime? Detect(History history, int emaPeriod, decimal adxMin)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(emaPeriod);
        if (HigherTimeframe.Closed(history, Minutes, LookbackBars) is not { } higher)
        {
            return null;
        }

        if (!higher.Has(emaPeriod + RiseBars))
        {
            return null;
        }

        if (adxMin > 0)
        {
            if (!higher.Has((AdxPeriod * 2) + 1))
            {
                return null;
            }

            if (Indicators.Adx(higher, AdxPeriod) < adxMin)
            {
                return MarketRegime.Sideways;
            }
        }

        var ema = Indicators.Ema(higher, emaPeriod);
        var before = Indicators.Ema(higher, emaPeriod, offset: RiseBars);
        var close = higher.Current.Close;

        if (close > ema && ema > before)
        {
            return MarketRegime.Up;
        }

        return close < ema && ema < before ? MarketRegime.Down : MarketRegime.Sideways;
    }
}

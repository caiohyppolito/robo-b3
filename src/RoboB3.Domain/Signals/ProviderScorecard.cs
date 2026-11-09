using System.Globalization;
using RoboB3.Domain.Common;

namespace RoboB3.Domain.Signals;

/// <summary>Resultado de um mês civil, para medir consistência em vez de olhar só o total.</summary>
public sealed record MonthlyResult(int Year, int Month, int Trades, decimal NetProfit);

/// <summary>Ficha de uma fonte de sinais. Os números são do terreno declarado em <see cref="Basis"/>.</summary>
public sealed record ProviderScorecard(
    string ProviderKey,
    ResultBasis Basis,
    int Announced,
    int Unreadable,
    int Executed,
    decimal TriggerRatePercent,
    decimal WinRatePercent,
    decimal GrossProfit,
    decimal NetProfit,
    decimal ProfitFactor,
    decimal ExpectancyPerTrade,
    decimal ExpectancyInR,
    decimal MaxDrawdown,
    decimal SharpePerTrade,
    decimal SortinoPerTrade,
    decimal AverageRewardToRisk,
    int MaxConsecutiveLosses,
    IReadOnlyList<MonthlyResult> Months,
    decimal PositiveMonthsPercent,
    int AmbiguousTrades,
    decimal? Score,
    string Verdict);

/// <summary>
/// Monta a ficha de uma fonte a partir dos sinais já reconstruídos.
///
/// <para>A nota de 0 a 100 é deliberadamente surda para taxa de acerto: ela tem peso zero. Uma fonte
/// que acerta 80% das vezes e devolve tudo num stop largo é pior que uma que acerta 35% com alvo
/// distante, e a taxa de acerto não distingue as duas. O que pontua é a expectativa em múltiplos do
/// risco, o retorno ajustado à oscilação, a consistência mês a mês e a recuperação do pior mergulho.</para>
///
/// <para>A nota inteira é encolhida por <c>n / (n + 30)</c>: com 10 operações nenhuma fonte passa de
/// um quarto da nota, por bem que tenha ido. Sem isso, três acertos em sequência valeriam 100.</para>
/// </summary>
public static class ProviderRanking
{
    /// <summary>Abaixo disto não há nota: não é zero, é "ainda não se sabe".</summary>
    public const int MinimumExecuted = 20;

    /// <summary>Meia-vida da confiança: com 30 operações a nota vale metade do que mediu.</summary>
    private const decimal ShrinkageTrades = 30m;

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    /// <param name="outcomes">Sinais reconstruídos, todos da mesma fonte e do mesmo terreno.</param>
    /// <param name="unreadable">Mensagens da fonte que não viraram sinal, para medir o ruído dela.</param>
    public static ProviderScorecard Build(IReadOnlyList<SignalOutcome> outcomes, int unreadable = 0)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        if (outcomes.Count == 0)
        {
            throw new DomainException("Sem sinais reconstruídos não há ficha para montar.");
        }

        var providers = outcomes.Select(o => o.Signal.ProviderKey).Distinct(StringComparer.Ordinal).ToList();
        if (providers.Count > 1)
        {
            throw new DomainException($"A ficha é de uma fonte só; vieram {providers.Count}.");
        }

        var bases = outcomes.Select(o => o.Basis).Distinct().ToList();
        if (bases.Count > 1)
        {
            // Somar simulação com conta demo ou real produziria um número que não descreve nada.
            throw new DomainException("Resultado simulado não se soma a resultado de conta demo ou real.");
        }

        var executed = outcomes.Where(o => o.Executed).OrderBy(o => o.ExitTime).ToList();
        var announced = outcomes.Count;
        if (executed.Count == 0)
        {
            return Empty(providers[0], bases[0], announced, unreadable);
        }

        var wins = executed.Where(o => o.NetProfit > 0).ToList();
        var losses = executed.Where(o => o.NetProfit < 0).ToList();
        var profit = wins.Sum(o => o.NetProfit);
        var loss = Math.Abs(losses.Sum(o => o.NetProfit));
        var rMultiples = executed.Select(o => o.RMultiple).ToList();

        var months = executed
            .GroupBy(o => (o.ExitTime!.Value.Year, o.ExitTime!.Value.Month))
            .Select(g => new MonthlyResult(g.Key.Year, g.Key.Month, g.Count(), Math.Round(g.Sum(o => o.NetProfit), 2)))
            .OrderBy(m => m.Year).ThenBy(m => m.Month)
            .ToList();

        var net = executed.Sum(o => o.NetProfit);
        var drawdown = MaxDrawdown(executed.Select(o => o.NetProfit));
        var expectancyInR = Average(rMultiples);
        var sharpe = RiskAdjusted(rMultiples, downsideOnly: false);
        var sortino = RiskAdjusted(rMultiples, downsideOnly: true);
        var positiveMonths = months.Count == 0 ? 0m
            : Math.Round(100m * months.Count(m => m.NetProfit > 0) / months.Count, 1);

        var score = Score(executed.Count, expectancyInR, sharpe, positiveMonths, months.Count, net, drawdown);

        return new ProviderScorecard(
            providers[0],
            bases[0],
            announced,
            unreadable,
            executed.Count,
            Math.Round(100m * executed.Count / announced, 1),
            Math.Round(100m * wins.Count / executed.Count, 1),
            Math.Round(executed.Sum(o => o.GrossProfit), 2),
            Math.Round(net, 2),
            loss == 0m ? (profit > 0m ? 999m : 0m) : Math.Round(profit / loss, 2),
            Math.Round(net / executed.Count, 2),
            Math.Round(expectancyInR, 3),
            Math.Round(drawdown, 2),
            Math.Round(sharpe, 3),
            Math.Round(sortino, 3),
            Math.Round(Average(executed.Select(o => o.Signal.RewardToRisk).ToList()), 2),
            MaxConsecutiveLosses(executed),
            months,
            positiveMonths,
            executed.Count(o => o.AmbiguousBar),
            score,
            Verdict(executed.Count, score, net, expectancyInR, positiveMonths, bases[0]));
    }

    /// <summary>Ordena as fichas pela nota; sem nota, vai para o fim, porque não foi medida.</summary>
    public static IReadOnlyList<ProviderScorecard> Rank(IEnumerable<ProviderScorecard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        return cards
            .OrderByDescending(c => c.Score ?? -1m)
            .ThenByDescending(c => c.ExpectancyInR)
            .ThenBy(c => c.ProviderKey, StringComparer.Ordinal)
            .ToList();
    }

    private static decimal? Score(
        int trades, decimal expectancyInR, decimal sharpe, decimal positiveMonths, int months,
        decimal net, decimal drawdown)
    {
        if (trades < MinimumExecuted)
        {
            return null;
        }

        // Expectativa (35): meio risco ganho por operação é a nota cheia. Perder não pontua.
        var expectancy = 35m * Clamp(expectancyInR / 0.5m);

        // Retorno por unidade de oscilação (30): 0,30 por operação é a nota cheia.
        var volatility = 30m * Clamp(sharpe / 0.3m);

        // Consistência (20): proporção de meses positivos, limitada por quantos meses existem. Com
        // dois meses bons a fonte não demonstrou consistência, demonstrou dois meses.
        var consistency = 20m * (positiveMonths / 100m) * Clamp(months / 6m);

        // Recuperação do pior mergulho (15): ganhar três vezes o mergulho é a nota cheia.
        var recovery = 15m * (drawdown <= 0m ? (net > 0m ? 1m : 0m) : Clamp(net / (3m * drawdown)));

        var raw = expectancy + volatility + consistency + recovery;
        var shrunk = raw * trades / (trades + ShrinkageTrades);
        return Math.Round(Math.Clamp(shrunk, 0m, 100m), 1);
    }

    private static string Verdict(
        int trades, decimal? score, decimal net, decimal expectancyInR, decimal positiveMonths, ResultBasis basis)
    {
        var terreno = basis switch
        {
            ResultBasis.Simulated => "reconstruído no histórico",
            ResultBasis.Demo => "medido na conta demo",
            _ => "medido na conta real",
        };

        if (score is null)
        {
            return string.Format(PtBr,
                "{0} sinais executados, abaixo dos {1} mínimos: sem nota. Não é nota zero, é amostra insuficiente.",
                trades, MinimumExecuted);
        }

        var leitura = score switch
        {
            < 20m => "o resultado não sustenta a fonte",
            < 45m => "há sinal de vida, longe de evidência",
            < 70m => "resultado consistente na amostra medida",
            _ => "resultado forte na amostra medida",
        };

        return string.Format(PtBr,
            "Nota {0:0.#}/100 ({1}): {2}. {3} operações, {4:C2} líquidos, expectativa de {5:0.###}R por operação, "
            + "{6:0.#}% dos meses positivos. A nota mede o passado anunciado por esta fonte, não autoriza seguir "
            + "os sinais dela: a decisão de operar continua exigindo evidência fora da amostra e conta demo.",
            score, terreno, leitura, trades, net, expectancyInR, positiveMonths);
    }

    private static ProviderScorecard Empty(string provider, ResultBasis basis, int announced, int unreadable) =>
        new(provider, basis, announced, unreadable, 0, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0,
            [], 0m, 0, null,
            string.Format(PtBr,
                "{0} sinais lidos e nenhum alcançado pelo preço: a fonte anuncia entradas que o mercado não visitou.",
                announced));

    private static int MaxConsecutiveLosses(IEnumerable<SignalOutcome> executed)
    {
        var worst = 0;
        var run = 0;
        foreach (var outcome in executed)
        {
            run = outcome.NetProfit < 0 ? run + 1 : 0;
            worst = Math.Max(worst, run);
        }

        return worst;
    }

    /// <summary>Pior mergulho da curva acumulada, em dinheiro (não em percentual: não há patrimônio aqui).</summary>
    private static decimal MaxDrawdown(IEnumerable<decimal> profits)
    {
        var cumulative = 0m;
        var peak = 0m;
        var worst = 0m;
        foreach (var profit in profits)
        {
            cumulative += profit;
            peak = Math.Max(peak, cumulative);
            worst = Math.Max(worst, peak - cumulative);
        }

        return worst;
    }

    private static decimal RiskAdjusted(IReadOnlyList<decimal> values, bool downsideOnly)
    {
        if (values.Count < 2)
        {
            return 0m;
        }

        var mean = Average(values);
        var basis = downsideOnly ? values.Where(v => v < 0m).ToList() : values;
        if (basis.Count == 0)
        {
            return mean > 0m ? 999m : 0m;
        }

        var variance = basis.Sum(v => (v - (downsideOnly ? 0m : mean)) * (v - (downsideOnly ? 0m : mean))) / basis.Count;
        if (variance <= 0m)
        {
            return mean > 0m ? 999m : 0m;
        }

        return mean / (decimal)Math.Sqrt((double)variance);
    }

    private static decimal Average(IReadOnlyList<decimal> values) =>
        values.Count == 0 ? 0m : values.Sum() / values.Count;

    private static decimal Clamp(decimal value) => Math.Clamp(value, 0m, 1m);
}

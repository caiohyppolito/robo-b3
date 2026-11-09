using System.Globalization;

namespace RoboB3.Domain.Backtesting;

/// <summary>Quantos caminhos sortear, com que semente e a partir de que mergulho a conta é considerada perdida.</summary>
public sealed record MonteCarloRequest(int Paths = 2000, int Seed = 20_261_109, decimal RuinDrawdownPercent = 20m);

public sealed record MonteCarloResult(
    int Paths,
    int TradesPerPath,
    decimal NegativePathsPercent,
    decimal ReturnP5Percent,
    decimal ReturnP50Percent,
    decimal ReturnP95Percent,
    decimal DrawdownP50Percent,
    decimal DrawdownP95Percent,
    decimal WorstDrawdownPercent,
    decimal RuinProbabilityPercent,
    string Verdict);

/// <summary>
/// Reembaralha as operações já realizadas para separar o resultado da ordem em que ele aconteceu.
///
/// <para>O problema que isto resolve: um backtest entrega <b>um</b> caminho, e a ordem das operações
/// nesse caminho é acidente. As mesmas operações em outra sequência podem produzir um mergulho que
/// estouraria o limite de perda — e aí o robô teria sido desligado antes de chegar ao resultado final
/// que o backtest mostra. Sorteando as operações com reposição, mede-se em que fração dos caminhos
/// possíveis o resultado continua de pé.</para>
///
/// <para><b>O que isto não mede:</b> o sorteio supõe operações independentes e de mesma distribuição.
/// Se a vantagem da estratégia depende do regime de mercado, essa suposição é falsa, e nenhuma
/// quantidade de caminhos conserta isso. Isto mede sorte de sequência, não risco de regime — e não
/// cria vantagem onde a amostra não tem.</para>
/// </summary>
public static class MonteCarloSimulation
{
    /// <summary>Abaixo disto o sorteio só repetiria as mesmas poucas operações: não há o que medir.</summary>
    public const int MinimumTrades = 20;

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    /// <param name="tradeProfits">Resultado líquido de cada operação, de preferência fora da amostra.</param>
    /// <param name="initialCapital">Patrimônio inicial, para converter dinheiro em percentual.</param>
    /// <returns><c>null</c> quando não há amostra para sortear — nunca um número inventado.</returns>
    public static MonteCarloResult? Run(
        IReadOnlyList<decimal> tradeProfits,
        decimal initialCapital,
        MonteCarloRequest? request = null)
    {
        ArgumentNullException.ThrowIfNull(tradeProfits);
        request ??= new MonteCarloRequest();
        if (tradeProfits.Count < MinimumTrades || initialCapital <= 0m || request.Paths < 1)
        {
            return null;
        }

        var trades = tradeProfits.Count;
        var returns = new decimal[request.Paths];
        var drawdowns = new decimal[request.Paths];
        var negative = 0;
        var ruined = 0;
        var random = new Lcg(request.Seed);

        for (var path = 0; path < request.Paths; path++)
        {
            var equity = initialCapital;
            var peak = initialCapital;
            var worst = 0m;

            for (var i = 0; i < trades; i++)
            {
                equity += tradeProfits[random.Next(trades)];
                peak = Math.Max(peak, equity);
                worst = Math.Max(worst, peak == 0m ? 0m : 100m * (peak - equity) / peak);
            }

            returns[path] = 100m * (equity - initialCapital) / initialCapital;
            drawdowns[path] = worst;
            if (equity < initialCapital)
            {
                negative++;
            }

            if (worst >= request.RuinDrawdownPercent)
            {
                ruined++;
            }
        }

        Array.Sort(returns);
        Array.Sort(drawdowns);

        var negativePercent = Math.Round(100m * negative / request.Paths, 1);
        var ruinPercent = Math.Round(100m * ruined / request.Paths, 1);
        var drawdownP95 = Percentile(drawdowns, 95);

        return new MonteCarloResult(
            request.Paths,
            trades,
            negativePercent,
            Percentile(returns, 5),
            Percentile(returns, 50),
            Percentile(returns, 95),
            Percentile(drawdowns, 50),
            drawdownP95,
            Math.Round(drawdowns[^1], 2),
            ruinPercent,
            Verdict(negativePercent, ruinPercent, drawdownP95, request.RuinDrawdownPercent));
    }

    private static string Verdict(
        decimal negativePercent, decimal ruinPercent, decimal drawdownP95, decimal ruinThreshold)
    {
        var leitura = negativePercent switch
        {
            >= 50m => "na maioria das ordens possíveis das mesmas operações o resultado é negativo: o ganho do backtest foi a sequência, não a estratégia",
            >= 25m => "um quarto ou mais das ordens possíveis termina no vermelho",
            >= 10m => "o resultado positivo sobrevive à maioria das ordens possíveis",
            _ => "o resultado positivo sobrevive a quase toda ordem possível",
        };

        return string.Format(PtBr,
            "{0:0.#}% dos caminhos terminam negativos e {1:0.#}% passam de {2:0.#}% de mergulho: {3}. "
            + "O mergulho de 95% dos caminhos fica em {4:0.##}% — é esse, e não o do backtest, que o limite "
            + "de risco precisa aguentar. O sorteio mede sorte de sequência; não mede mudança de regime.",
            negativePercent, ruinPercent, ruinThreshold, leitura, drawdownP95);
    }

    private static decimal Percentile(decimal[] sorted, int percentile)
    {
        var index = (int)Math.Round((percentile / 100.0) * (sorted.Length - 1), MidpointRounding.AwayFromZero);
        return Math.Round(sorted[Math.Clamp(index, 0, sorted.Length - 1)], 2);
    }

    /// <summary>
    /// Gerador congruente linear (Numerical Recipes). Próprio, e não <see cref="Random"/>, para que o
    /// mesmo relatório saia igual em qualquer versão do runtime: um número de risco que muda sozinho
    /// entre execuções não serve para decidir nada.
    /// </summary>
    private sealed class Lcg(int seed)
    {
        private uint _state = (uint)(seed == 0 ? 1 : seed);

        public int Next(int exclusiveUpperBound)
        {
            _state = unchecked((_state * 1664525u) + 1013904223u);
            return (int)(((ulong)_state * (ulong)exclusiveUpperBound) >> 32);
        }
    }
}

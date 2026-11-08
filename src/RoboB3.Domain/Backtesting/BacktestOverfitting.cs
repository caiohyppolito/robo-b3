using RoboB3.Domain.Common;

namespace RoboB3.Domain.Backtesting;

/// <summary>
/// Quanto do melhor resultado de uma grade é vantagem e quanto é só escolha.
///
/// <para><b>O problema.</b> Toda grade devolve uma melhor célula, e ela ganhou por <b>ter sido
/// escolhida depois de ver o resultado</b>. Guardar "testamos 194 combinações" em
/// <see cref="ResearchExperiment.Trials"/> ajuda quem lê a descontar na cabeça, mas não é número.
/// Aqui as duas medidas são: a <b>probabilidade de sobreajuste</b> (PBO), que responde "qual a
/// chance de a vencedora dentro da amostra ficar abaixo da mediana fora dela", e o <b>Sharpe
/// Deflacionado</b> (DSR), que responde "qual Sharpe o acaso produziria no melhor de N tentativas,
/// e o observado passa disso".</para>
///
/// <para><b>Por que o CSCV é melhor que o corte único que a comparação usa.</b> Um corte
/// cronológico põe um pedaço do período dentro e o outro fora — e quando os dois pedaços são
/// regimes diferentes, o que se mede é a troca de regime, não a degradação da estratégia. O CSCV
/// parte a série em S blocos e avalia <b>todas</b> as C(S, S/2) maneiras de usar metade dentro e
/// metade fora: cada bloco serve de dentro e de fora em partições diferentes, e o viés de um corte
/// específico se dissolve na média.</para>
///
/// <para><b>O que estas medidas NÃO fazem.</b> Não transformam estratégia ruim em boa e não
/// autorizam nada. PBO baixo significa "a escolha da grade não parece ser só sorte"; não significa
/// que a estratégia ganha dinheiro. E duas limitações viajam junto com o número: o CSCV supõe
/// blocos aproximadamente estacionários e permutáveis, e <b>combinações descartadas antes de montar
/// a matriz não entram na conta</b> — quem jogou metade da grade fora por inspeção e só então mediu
/// o PBO mediu uma grade que não existiu.</para>
///
/// <para>Métodos de Bailey, Borwein, López de Prado e Zhu (The Probability of Backtest Overfitting,
/// 2015) e de Bailey e López de Prado (The Deflated Sharpe Ratio, 2014). O erro padrão do Sharpe
/// corrigido por assimetria e curtose é de Mertens (2002). Portado do InvestBot, projeto do mesmo
/// autor, com os identificadores traduzidos para a convenção deste repositório.</para>
/// </summary>
public static class BacktestOverfitting
{
    /// <summary>
    /// Blocos padrão do CSCV. Oito, e não os dezesseis da literatura, porque aqui a linha da matriz
    /// é um <b>mês</b>: três ou quatro anos de histórico dão algo como 40 linhas, e dezesseis blocos
    /// deixariam cada um com duas. Oito dá C(8,4) = 70 partições com blocos utilizáveis.
    /// </summary>
    public const int DefaultBlocks = 8;

    /// <summary>Teto de blocos. C(S, S/2) cresce rápido — 16 blocos já são 12.870 partições.</summary>
    public const int MaxBlocks = 16;

    /// <summary>Constante de Euler-Mascheroni, que entra na esperança do máximo de N normais.</summary>
    private const double Euler = 0.5772156649015329;

    /// <summary>
    /// Probabilidade de sobreajuste pelo CSCV.
    ///
    /// <para><b>As linhas têm de estar alinhadas no tempo entre as configurações</b>, e é por isso
    /// que a entrada é uma série por <b>período de calendário</b> (mês, tipicamente) e não por
    /// operação: cada configuração produz um número diferente de operações, em instantes
    /// diferentes, e empilhar "a 1ª operação de cada" compararia março de uma com agosto de outra.
    /// Período sem operação entra como zero, que é o resultado verdadeiro daquele mês.</para>
    ///
    /// <para>Devolve nulo quando não há o que medir — menos de duas configurações, séries de
    /// tamanhos diferentes ou períodos insuficientes para os blocos pedidos. Nulo, e não um PBO
    /// qualquer: um número aqui seria lido como medida.</para>
    /// </summary>
    /// <param name="configurations">
    /// Uma série por configuração testada, todas do mesmo tamanho e no mesmo calendário.
    /// <b>Inclua todas as que foram testadas</b>, não só as que sobreviveram a uma primeira olhada.
    /// </param>
    /// <param name="blocks">Número de blocos, par e entre 4 e <see cref="MaxBlocks"/>.</param>
    public static OverfittingResult? ProbabilityOfOverfitting(
        IReadOnlyList<ConfigurationSeries> configurations,
        int blocks = DefaultBlocks)
    {
        ArgumentNullException.ThrowIfNull(configurations);

        if (configurations.Count < 2 || blocks < 4 || blocks > MaxBlocks || blocks % 2 != 0)
        {
            return null;
        }

        var periods = configurations[0].Returns.Count;
        if (configurations.Any(c => c.Returns.Count != periods) || periods < blocks)
        {
            return null;
        }

        // A sobra que não forma bloco inteiro sai pelas linhas MAIS ANTIGAS: descartar as recentes
        // jogaria fora justamente o pedaço que ainda pode ser conferido adiante.
        var dropped = periods % blocks;
        var used = periods - dropped;
        var blockSize = used / blocks;

        var n = configurations.Count;
        var series = configurations.Select(c => c.Returns.Select(static v => (double)v).ToArray()).ToArray();

        var below = 0;
        var partitions = 0;
        var logits = new List<double>();
        var wins = new int[n];

        foreach (var inSample in Combinations(blocks, blocks / 2))
        {
            var isInSample = new bool[blocks];
            foreach (var b in inSample)
            {
                isInSample[b] = true;
            }

            var rowsIn = RowsOf(isInSample, true, blocks, blockSize, dropped);
            var rowsOut = RowsOf(isInSample, false, blocks, blockSize, dropped);

            var sharpeIn = new double[n];
            var sharpeOut = new double[n];
            for (var i = 0; i < n; i++)
            {
                sharpeIn[i] = Sharpe(series[i], rowsIn);
                sharpeOut[i] = Sharpe(series[i], rowsOut);
            }

            // Empate resolvido pelo menor índice: a escolha precisa ser determinística, senão o
            // mesmo PBO muda entre execuções e deixa de ser conferível.
            var winner = 0;
            for (var i = 1; i < n; i++)
            {
                if (sharpeIn[i] > sharpeIn[winner])
                {
                    winner = i;
                }
            }

            wins[winner]++;

            // Posto da vencedora entre os desempenhos FORA da amostra, de 1 (pior) a n (melhor).
            // Empates valem meio posto, para não premiar nem punir a ordem do laço.
            double rank = 1;
            for (var i = 0; i < n; i++)
            {
                if (i == winner)
                {
                    continue;
                }

                if (sharpeOut[i] < sharpeOut[winner])
                {
                    rank += 1;
                }
                else if (sharpeOut[i] == sharpeOut[winner])
                {
                    rank += 0.5;
                }
            }

            // Dividir por n+1, e não por n, mantém ômega estritamente dentro de (0,1): o logit de 0
            // ou de 1 seria infinito, e um infinito aqui contaminaria a mediana.
            var omega = rank / (n + 1);
            logits.Add(Math.Log(omega / (1 - omega)));
            if (omega < 0.5)
            {
                below++;
            }

            partitions++;
        }

        if (partitions == 0)
        {
            return null;
        }

        logits.Sort();
        var median = logits.Count % 2 == 1
            ? logits[logits.Count / 2]
            : (logits[(logits.Count / 2) - 1] + logits[logits.Count / 2]) / 2;

        var mostFrequent = Enumerable.Range(0, n)
            .OrderByDescending(i => wins[i])
            .ThenBy(i => i)
            .Take(3)
            .Where(i => wins[i] > 0)
            .Select(i => $"{configurations[i].Label} ({wins[i]} de {partitions})")
            .ToList();

        return new OverfittingResult(
            ProbabilityOfOverfitting: (double)below / partitions,
            Partitions: partitions,
            Blocks: blocks,
            PeriodsUsed: used,
            PeriodsDropped: dropped,
            MedianLogit: median,
            MostFrequentWinners: mostFrequent);
    }

    /// <summary>
    /// Sharpe Deflacionado: a probabilidade de o Sharpe verdadeiro ser positivo, <b>descontando</b>
    /// que o resultado observado é o melhor de N tentativas.
    ///
    /// <para>Se alguém testa N configurações de puro ruído, a melhor delas terá Sharpe positivo só
    /// por ser a melhor — e quanto maior o N, maior esse Sharpe. O DSR calcula esse <b>limiar do
    /// acaso</b> e só chama de vantagem o que passa dele, corrigindo ainda pela assimetria e pela
    /// curtose dos retornos, porque o erro padrão do Sharpe depende das duas.</para>
    ///
    /// <para>Com <paramref name="trials"/> igual a 1 não houve seleção, o limiar é zero e o
    /// resultado vira o Sharpe probabilístico simples: é o caso de uma estratégia medida uma vez,
    /// sem grade.</para>
    /// </summary>
    /// <param name="returns">Retornos por período da configuração escolhida.</param>
    /// <param name="trials">Quantas configurações foram testadas antes de escolher esta.</param>
    /// <param name="varianceOfSharpes">
    /// Variância dos Sharpes das tentativas. É o que dá escala ao limiar do acaso: grade cujas
    /// células dão resultados muito diferentes entre si produz um máximo mais alto por acaso.
    /// </param>
    public static DeflatedSharpeResult? DeflatedSharpe(
        IReadOnlyList<decimal> returns,
        int trials,
        double varianceOfSharpes)
    {
        ArgumentNullException.ThrowIfNull(returns);

        // Assimetria e curtose sobre menos de quatro observações não são estimativas, são ruído com
        // nome de momento — e elas entram no denominador.
        if (returns.Count < 4 || trials < 1 || varianceOfSharpes < 0 || double.IsNaN(varianceOfSharpes))
        {
            return null;
        }

        var x = returns.Select(static v => (double)v).ToArray();
        var t = x.Length;
        var mean = x.Average();

        var m2 = x.Sum(v => (v - mean) * (v - mean)) / t;
        if (m2 <= 0)
        {
            return null;
        }

        var m3 = x.Sum(v => Math.Pow(v - mean, 3)) / t;
        var m4 = x.Sum(v => Math.Pow(v - mean, 4)) / t;
        var sampleDeviation = Math.Sqrt(x.Sum(v => (v - mean) * (v - mean)) / (t - 1));
        if (sampleDeviation <= 0)
        {
            return null;
        }

        var sharpe = mean / sampleDeviation;
        var skewness = m3 / Math.Pow(m2, 1.5);
        var kurtosis = m4 / (m2 * m2);

        // Esperança do máximo de N normais padrão. Com uma tentativa não há seleção a descontar.
        var threshold = trials == 1
            ? 0d
            : Math.Sqrt(varianceOfSharpes) *
              (((1 - Euler) * NormalDistribution.InverseCdf(1 - (1d / trials)))
                + (Euler * NormalDistribution.InverseCdf(1 - (1d / (trials * Math.E)))));

        // Erro padrão do Sharpe corrigido por assimetria e curtose. Denominador não positivo
        // significa momentos extremos demais para a correção valer — devolver um número aqui seria
        // inventar precisão.
        var variance = 1 - (skewness * sharpe) + ((kurtosis - 1) / 4d * sharpe * sharpe);
        if (variance <= 0)
        {
            return null;
        }

        var z = (sharpe - threshold) * Math.Sqrt(t - 1) / Math.Sqrt(variance);

        return new DeflatedSharpeResult(
            ObservedSharpe: sharpe,
            ChanceThreshold: threshold,
            Probability: NormalDistribution.Cdf(z),
            Trials: trials,
            Observations: t,
            Skewness: skewness,
            Kurtosis: kurtosis);
    }

    /// <summary>
    /// Sharpe sobre as linhas indicadas.
    ///
    /// <para>Série sem dispersão não tem Sharpe finito, e aqui isso não é problema: o valor só é
    /// usado em <b>comparações</b> — qual configuração venceu, e em que posto ela ficou —, nunca em
    /// aritmética. Infinito ordena corretamente; média zero sem dispersão é ausência de informação,
    /// e vale zero.</para>
    /// </summary>
    private static double Sharpe(double[] series, int[] rows)
    {
        if (rows.Length < 2)
        {
            return 0d;
        }

        double sum = 0;
        foreach (var i in rows)
        {
            sum += series[i];
        }

        var mean = sum / rows.Length;

        double squares = 0;
        foreach (var i in rows)
        {
            squares += (series[i] - mean) * (series[i] - mean);
        }

        var deviation = Math.Sqrt(squares / (rows.Length - 1));
        if (deviation > 0)
        {
            return mean / deviation;
        }

        return mean > 0 ? double.PositiveInfinity : mean < 0 ? double.NegativeInfinity : 0d;
    }

    private static int[] RowsOf(bool[] isInSample, bool wantInSample, int blocks, int size, int offset)
    {
        var rows = new List<int>(blocks / 2 * size);
        for (var b = 0; b < blocks; b++)
        {
            if (isInSample[b] != wantInSample)
            {
                continue;
            }

            var start = offset + (b * size);
            for (var i = start; i < start + size; i++)
            {
                rows.Add(i);
            }
        }

        return [.. rows];
    }

    /// <summary>Todas as combinações de <paramref name="chosen"/> índices entre 0 e n-1.</summary>
    private static IEnumerable<int[]> Combinations(int n, int chosen)
    {
        var indices = Enumerable.Range(0, chosen).ToArray();

        while (true)
        {
            yield return [.. indices];

            var i = chosen - 1;
            while (i >= 0 && indices[i] == n - chosen + i)
            {
                i--;
            }

            if (i < 0)
            {
                break;
            }

            indices[i]++;
            for (var j = i + 1; j < chosen; j++)
            {
                indices[j] = indices[j - 1] + 1;
            }
        }
    }
}

/// <summary>Série de resultados por período de calendário de uma configuração testada.</summary>
public sealed record ConfigurationSeries(string Label, IReadOnlyList<decimal> Returns);

/// <summary>
/// <paramref name="ProbabilityOfOverfitting"/> é a fração das partições em que a vencedora dentro da
/// amostra ficou <b>abaixo da mediana</b> fora dela. Perto de 0,5 é o que o puro ruído produz; acima
/// disso, a grade está escolhendo o que não se repete.
/// </summary>
public sealed record OverfittingResult(
    double ProbabilityOfOverfitting,
    int Partitions,
    int Blocks,
    int PeriodsUsed,
    int PeriodsDropped,
    double MedianLogit,
    IReadOnlyList<string> MostFrequentWinners);

/// <summary>
/// <paramref name="Probability"/> é a chance de o Sharpe verdadeiro ser positivo depois de descontar
/// a seleção. <paramref name="ChanceThreshold"/> é o Sharpe que o melhor de <paramref name="Trials"/>
/// tentativas de puro ruído alcançaria.
/// </summary>
public sealed record DeflatedSharpeResult(
    double ObservedSharpe,
    double ChanceThreshold,
    double Probability,
    int Trials,
    int Observations,
    double Skewness,
    double Kurtosis);

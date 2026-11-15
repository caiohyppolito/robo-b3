using System.Collections.Concurrent;
using RoboB3.Application.Abstractions;
using RoboB3.Domain.Backtesting;
using RoboB3.Domain.Common;
using RoboB3.Domain.MarketData;
using RoboB3.Domain.Strategies;

namespace RoboB3.Application.Backtesting;

public sealed record OverfittingRequest(
    string Symbol,
    string StrategyKey,
    DateOnly? From,
    DateOnly? To,
    SimulationSettings Settings,
    Timeframe Timeframe = Timeframe.D1,
    bool FlattenAtDayEnd = false,
    int Blocks = BacktestOverfitting.DefaultBlocks);

/// <summary>Uma célula da grade e o que ela produziu no período inteiro.</summary>
public sealed record GridCell(
    string Label,
    IReadOnlyDictionary<string, decimal> Parameters,
    int Trades,
    decimal NetProfit,
    decimal MonthlySharpe);

public sealed record OverfittingReport(
    string Symbol,
    string StrategyKey,
    string StrategyName,
    DateOnly From,
    DateOnly To,
    int CellCount,
    int Months,
    OverfittingResult? Overfitting,
    DeflatedSharpeResult? DeflatedSharpe,
    GridCell? BestCell,
    IReadOnlyList<GridCell> Cells,
    string Verdict,
    Guid ExperimentId);

/// <summary>
/// Responde quanto da melhor célula da grade é vantagem e quanto é escolha.
///
/// <para>A comparação de estratégias escolhe os parâmetros dentro da amostra e mede fora, o que é
/// honesto mas depende de <b>um</b> corte: quando as duas metades são regimes diferentes, o que se
/// mede é a troca de regime. Aqui a grade inteira roda no período inteiro, o resultado de cada
/// célula é empilhado <b>por mês</b> (calendário comum, mês sem operação vale zero) e o CSCV avalia
/// todas as C(S, S/2) maneiras de usar metade dos blocos dentro e metade fora.</para>
///
/// <para>Nada aqui autoriza operar: o PBO diz se a <b>escolha</b> da grade carrega informação, não
/// se a estratégia ganha dinheiro.</para>
/// </summary>
public sealed class OverfittingService(
    BacktestService backtests,
    IExperimentRepository experiments,
    IUnitOfWork unitOfWork,
    TimeProvider clock)
{
    public async Task<OverfittingReport> MeasureAsync(OverfittingRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Blocks < 4 || request.Blocks > BacktestOverfitting.MaxBlocks || request.Blocks % 2 != 0)
        {
            throw new DomainException($"Use um número par de blocos entre 4 e {BacktestOverfitting.MaxBlocks}.");
        }

        var definition = StrategyCatalog.Get(request.StrategyKey);
        var grid = definition.Grid().ToList();
        if (grid.Count < 2)
        {
            throw new DomainException($"{definition.Name} não tem grade de parâmetros: não há escolha a descontar.");
        }

        var intraday = request.Timeframe != Timeframe.D1;
        if (request.FlattenAtDayEnd && !intraday)
        {
            throw new DomainException("Day trade precisa de barras intradiárias (M1, M5, M15 ou H1).");
        }

        var (from, to) = backtests.ResolvePeriod(request.From, request.To);
        var settings = await backtests.BuildSettingsAsync(request.Settings, cancellationToken, request.FlattenAtDayEnd, (from, to));
        var (asset, bars) = await backtests.LoadBarsAsync(request.Symbol, from, to, cancellationToken, request.Timeframe);
        var start = BacktestService.FirstIndexOnOrAfter(bars, from);
        var instrument = InstrumentSpec.For(asset);

        // Calendário comum: todos os meses do período, para que as séries fiquem alinhadas no tempo.
        // Empilhar "o 1º mês com operação de cada célula" compararia março de uma com agosto de outra.
        var months = MonthsBetween(bars[start].Date, bars[^1].Date);
        if (months.Count < request.Blocks)
        {
            throw new DomainException($"{months.Count} meses no período: o CSCV com {request.Blocks} blocos precisa de pelo menos {request.Blocks}.");
        }

        var measured = new ConcurrentBag<(ConfigurationSeries Series, GridCell Cell)>();

        // Cálculo puro e independente por célula: paraleliza com segurança.
        Parallel.ForEach(grid, new ParallelOptions { CancellationToken = cancellationToken }, parameters =>
        {
            var result = BacktestEngine.Run(bars, definition.Create(parameters), parameters, instrument, settings, start);
            var byMonth = result.Trades
                .GroupBy(t => new DateOnly(t.ExitDate.Year, t.ExitDate.Month, 1))
                .ToDictionary(g => g.Key, g => g.Sum(t => t.NetProfit));

            var monthly = months.Select(m => byMonth.TryGetValue(m, out var net) ? net : 0m).ToList();
            var label = parameters.ToString();
            measured.Add((
                new ConfigurationSeries(label, monthly),
                new GridCell(label, parameters.Values, result.Metrics.Trades, result.Trades.Sum(t => t.NetProfit), MonthlySharpe(monthly))));
        });

        // Ordem fixa: o PBO resolve empate pelo menor índice, então a ordem de entrada precisa ser
        // determinística, senão o mesmo dado devolve números diferentes entre execuções.
        var ordered = measured.OrderBy(x => x.Cell.Label, StringComparer.Ordinal).ToList();
        var series = ordered.Select(x => x.Series).ToList();
        var cells = ordered.Select(x => x.Cell).ToList();

        var overfitting = BacktestOverfitting.ProbabilityOfOverfitting(series, request.Blocks);

        // A melhor célula é a que alguém escolheria olhando o período inteiro — e é exatamente essa
        // escolha que o DSR desconta.
        var best = cells.OrderByDescending(c => c.MonthlySharpe).ThenBy(c => c.Label, StringComparer.Ordinal).FirstOrDefault();
        var sharpes = cells.Select(c => (double)c.MonthlySharpe).ToList();
        var meanSharpe = sharpes.Average();
        var varianceOfSharpes = sharpes.Count > 1
            ? sharpes.Sum(s => (s - meanSharpe) * (s - meanSharpe)) / (sharpes.Count - 1)
            : 0d;

        var bestSeries = best is null ? null : series.First(s => s.Label == best.Label);
        var deflated = bestSeries is null
            ? null
            : BacktestOverfitting.DeflatedSharpe(bestSeries.Returns, cells.Count, varianceOfSharpes);

        var verdict = Verdict(definition.Name, overfitting, deflated, cells);
        var experiment = new ResearchExperiment(
            "sobreajuste-cscv",
            $"{request.Symbol} {request.Timeframe}{(request.FlattenAtDayEnd ? " day trade" : "")}, {definition.Key}, {cells.Count} células, {months.Count} meses, {request.Blocks} blocos, custos {settings.Costs.FeesPercent}% + {settings.Costs.FuturesFeePerContract}/contrato + {settings.Costs.SlippageTicks} tick",
            cells.Count,
            System.Text.Json.JsonSerializer.Serialize(new { overfitting, deflated, best }),
            CodeVersion.Current,
            clock.GetUtcNow());
        experiments.Add(experiment);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return new OverfittingReport(
            request.Symbol,
            definition.Key,
            definition.Name,
            bars[start].Date,
            bars[^1].Date,
            cells.Count,
            months.Count,
            overfitting,
            deflated,
            best,
            cells.OrderByDescending(c => c.MonthlySharpe).ToList(),
            verdict,
            experiment.Id);
    }

    /// <summary>Primeiro dia de cada mês entre as duas datas, inclusive.</summary>
    internal static List<DateOnly> MonthsBetween(DateOnly from, DateOnly to)
    {
        var months = new List<DateOnly>();
        var cursor = new DateOnly(from.Year, from.Month, 1);
        var last = new DateOnly(to.Year, to.Month, 1);
        while (cursor <= last)
        {
            months.Add(cursor);
            cursor = cursor.AddMonths(1);
        }

        return months;
    }

    /// <summary>Sharpe dos resultados mensais, sem anualizar: só serve para ordenar células entre si.</summary>
    private static decimal MonthlySharpe(IReadOnlyList<decimal> monthly)
    {
        if (monthly.Count < 2)
        {
            return 0m;
        }

        var values = monthly.Select(v => (double)v).ToList();
        var mean = values.Average();
        var deviation = Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1));
        return deviation > 0 ? Math.Round((decimal)(mean / deviation), 4) : 0m;
    }

    /// <summary>
    /// A leitura em português, com as três coisas que precisam viajar junto com o número: o PBO, o
    /// limiar do acaso e quantas células sequer operaram.
    /// </summary>
    private static string Verdict(
        string strategyName,
        OverfittingResult? overfitting,
        DeflatedSharpeResult? deflated,
        IReadOnlyList<GridCell> cells)
    {
        var parts = new List<string>();
        var withTrades = cells.Count(c => c.Trades > 0);
        if (withTrades < cells.Count)
        {
            parts.Add($"{cells.Count - withTrades} de {cells.Count} células não operaram no período.");
        }

        if (overfitting is null)
        {
            parts.Add("Não houve o que medir: sem células comparáveis ou sem meses suficientes para os blocos.");
        }
        else
        {
            var pbo = overfitting.ProbabilityOfOverfitting;
            parts.Add(pbo switch
            {
                >= 0.45 and <= 0.55 =>
                    $"PBO {pbo:0.000} em {overfitting.Partitions} partições: é o valor que o puro ruído produz por construção. A grade de {strategyName} não carrega informação sobre qual célula escolher.",
                > 0.55 =>
                    $"PBO {pbo:0.000} em {overfitting.Partitions} partições: a vencedora dentro da amostra fica abaixo da mediana fora dela na maioria das partições. A grade está escolhendo o que não se repete.",
                _ =>
                    $"PBO {pbo:0.000} em {overfitting.Partitions} partições: a escolha da grade não parece ser só sorte. Isso não diz que a estratégia ganha dinheiro.",
            });
        }

        if (deflated is not null)
        {
            parts.Add(deflated.ObservedSharpe <= deflated.ChanceThreshold
                ? $"Sharpe mensal observado {deflated.ObservedSharpe:0.0000} contra {deflated.ChanceThreshold:0.0000} que o acaso entrega no melhor de {deflated.Trials} tentativas: o observado não passa do limiar."
                : $"Sharpe mensal observado {deflated.ObservedSharpe:0.0000} passa do limiar do acaso ({deflated.ChanceThreshold:0.0000} no melhor de {deflated.Trials}); chance de o Sharpe verdadeiro ser positivo: {deflated.Probability:0.000}.");
        }

        parts.Add("Nada disto autoriza operar: mede a escolha dos parâmetros, não a vantagem.");
        return string.Join(" ", parts);
    }
}

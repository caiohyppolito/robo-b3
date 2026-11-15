using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using RoboB3.Application;
using RoboB3.Application.Backtesting;
using RoboB3.Domain.Backtesting;
using RoboB3.Domain.MarketData;
using RoboB3.Domain.Risk;
using RoboB3.Domain.Strategies;
using RoboB3.Infrastructure;
using RoboB3.Infrastructure.Persistence;

namespace RoboB3.Api.Infrastructure;

/// <summary>
/// Mede a MESMA estratégia nos MESMOS dados com e sem a proteção da posição aberta, e imprime as duas
/// colunas lado a lado.
///
/// <para>Existe porque ligar uma regra nova e dizer que ela melhora as coisas não é evidência: a comparação
/// precisa ser do mesmo histórico, com os mesmos custos e o mesmo risco por operação, mudando só a regra.
/// A separação dentro e fora da amostra vem junto, pela mesma razão — uma melhora que só aparece no pedaço
/// onde os parâmetros foram escolhidos não é melhora, é ajuste.</para>
///
/// <para>Uso: <c>dotnet run --project src/RoboB3.Api -- comparar-protecao WIN M5 1095</c>
/// (ativo, tempo gráfico e quantos dias olhar para trás; day trade é ligado em barras intradiárias).</para>
/// </summary>
internal static class ProtectionComparisonCommand
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static async Task<int> RunAsync(string[] args)
    {
        var symbol = args.Length > 1 ? args[1].ToUpperInvariant() : "WIN";
        var timeframe = Enum.TryParse<Timeframe>(args.Length > 2 ? args[2] : "M5", ignoreCase: true, out var tf) ? tf : Timeframe.M5;
        var lookbackDays = args.Length > 3 && int.TryParse(args[3], CultureInfo.InvariantCulture, out var days) ? days : 1095;

        var builder = Host.CreateApplicationBuilder(args);

        // A proteção vem DESLIGADA no projeto (ver ProtectionSettings.Disabled), e um comparador em que as
        // duas colunas são iguais não compara nada. Sem override na linha de comando, a coluna "com" mede o
        // conjunto de parâmetros candidato; com override, mede o que foi pedido.
        if (!args.Any(a => a.StartsWith("--Backtest:Protection:", StringComparison.OrdinalIgnoreCase)))
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Backtest:Protection:Mode"] = ProtectionSettings.Candidate.Mode.ToString(),
            });
        }

        builder.Services.AddApplication();
        builder.Services.AddInfrastructure(builder.Configuration);
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();

        var backtests = scope.ServiceProvider.GetRequiredService<BacktestService>();
        var db = scope.ServiceProvider.GetRequiredService<RoboB3DbContext>();
        var options = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<BacktestOptions>>().Value;

        var to = DateOnly.FromDateTime(DateTime.UtcNow);
        var from = to.AddDays(-lookbackDays);
        var intraday = timeframe != Timeframe.D1;

        var available = await db.Candles
            .Where(c => c.Symbol == symbol && c.Timeframe == timeframe)
            .OrderBy(c => c.OpenTime)
            .Select(c => c.OpenTime)
            .FirstOrDefaultAsync();
        if (available == default)
        {
            Console.Error.WriteLine($"Sem barras {timeframe} de {symbol} no banco. Nada a medir — e inventar número aqui seria pior que não ter.");
            return 1;
        }

        var first = DateOnly.FromDateTime(available.UtcDateTime);
        if (first > from)
        {
            from = first;
        }

        Console.WriteLine($"{symbol} {timeframe}, de {from:dd/MM/yyyy} a {to:dd/MM/yyyy}"
            + $" — custos: {options.FeesPercent}% + R$ {options.FuturesFeePerContract}/contrato, {options.SlippageTicks} tick de slippage.");
        Console.WriteLine($"Proteção medida: {Describe(options.Protection.ToDomain())}");
        Console.WriteLine();

        var keys = intraday
            ? new[] { StrategyKeys.EmaVwap, StrategyKeys.LevelBreakout, StrategyKeys.LevelBounce, StrategyKeys.Dunnigan }
            : new[] { StrategyKeys.SmaCross, StrategyKeys.DonchianBreakout, StrategyKeys.RsiMeanReversion, StrategyKeys.Dunnigan };

        Console.WriteLine("| estratégia | proteção | operações | acerto | ganho médio | perda média | expectativa/op (±95%) | profit factor | drawdown | retorno |");
        Console.WriteLine("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var key in keys)
        {
            foreach (var withProtection in new[] { false, true })
            {
                try
                {
                    var request = new BacktestRequest(
                        symbol,
                        key,
                        null,
                        from,
                        to,
                        new SimulationSettings(Protection: withProtection),
                        Timeframe: timeframe,
                        FlattenAtDayEnd: intraday);
                    var run = await backtests.RunAsync(request, CancellationToken.None);
                    Console.WriteLine(Row(key, withProtection, run));
                }
                catch (Domain.Common.DomainException ex)
                {
                    Console.WriteLine($"| {key} | {(withProtection ? "com" : "sem")} | — | — | — | — | — | — | — | {ex.Message} |");
                }
            }
        }

        return 0;
    }

    private static string Describe(ProtectionSettings p) => p.IsEnabled
        ? $"{p.Mode} (distância {(p.Mode == TrailMode.Atr ? $"{p.AtrMultiple}x ATR({p.AtrPeriod})" : $"{p.PercentOfPrice}% do preço")}), "
            + $"ativa em {p.ActivateAtR} R, passo mínimo {p.MinStepFraction} da distância, "
            + $"empate {(p.BreakevenAtR is { } be ? $"em {be} R" : "desligado")}"
        : "desligada";

    /// <summary>
    /// Ganho e perda médios saem das operações, não das métricas: é o par que mostra se a proteção trocou
    /// a cauda do ganho por menos perda, que é a pergunta toda.
    /// </summary>
    private static string Row(string key, bool withProtection, BacktestRun run)
    {
        var trades = run.Trades;
        var metrics = run.Metrics;
        var wins = trades.Where(t => t.NetProfit > 0).ToList();
        var losses = trades.Where(t => t.NetProfit <= 0).ToList();
        var averageWin = wins.Count == 0 ? 0m : wins.Average(t => t.NetProfit);
        var averageLoss = losses.Count == 0 ? 0m : losses.Average(t => t.NetProfit);
        var expectancy = trades.Count == 0 ? 0m : trades.Average(t => t.NetProfit);
        return string.Format(
            PtBr,
            "| {0} | {1} | {2} | {3:0.0}% | {4:N2} | {5:N2} | {6:N2} ± {10:N2} | {7:0.00} | {8:0.0}% | {9:0.0}% |",
            key,
            withProtection ? "com" : "sem",
            trades.Count,
            metrics.WinRatePercent,
            averageWin,
            averageLoss,
            expectancy,
            metrics.ProfitFactor,
            metrics.MaxDrawdownPercent,
            metrics.TotalReturnPercent,
            metrics.ExpectancyMargin95);
    }
}

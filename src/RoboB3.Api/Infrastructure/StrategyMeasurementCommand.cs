using System.Globalization;
using RoboB3.Application;
using RoboB3.Application.Backtesting;
using RoboB3.Domain.Backtesting;
using RoboB3.Domain.MarketData;
using RoboB3.Domain.Strategies;
using RoboB3.Infrastructure;

namespace RoboB3.Api.Infrastructure;

/// <summary>
/// Mede uma estratégia contra os cinco critérios de aceitação do projeto, nos dois futuros, e imprime o
/// veredito — inclusive quando ele é "não passou".
///
/// <para><b>Os cinco critérios</b>, fixados antes de medir para que a régua não siga o resultado:
/// profit factor acima de 1 <b>com custos e fora da amostra</b>; PBO abaixo de 0,5 na grade inteira;
/// Sharpe observado acima do limiar que o acaso entrega no melhor de N tentativas; expectativa por
/// operação cuja margem de 95% <b>não cruza o zero</b>; e drawdown não pior que o da estratégia de
/// comparação. Um critério reprovado reprova a hipótese: eles não se compensam.</para>
///
/// <para><b>Por que a estratégia de comparação importa.</b> Uma hipótese é sempre "isto é melhor que
/// aquilo". Medir o <c>regime-pullback</c> sozinho diria se ele ganha dinheiro, não se o regime do tempo
/// maior acrescenta algo — e é esta a pergunta. Com a base, as duas rodam nos mesmos dados, com os mesmos
/// custos e o mesmo risco por operação, mudando só a regra em teste.</para>
///
/// <para>Uso: <c>dotnet run --project src/RoboB3.Api -- medir-estrategia regime-pullback dunnigan-pullback M5 1200</c>
/// (estratégia, base de comparação ou <c>-</c> para nenhuma, tempo gráfico, dias de histórico).</para>
/// </summary>
internal static class StrategyMeasurementCommand
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Parte do histórico usada para escolher parâmetros; o resto nunca é visto pela otimização.</summary>
    private const decimal InSamplePercent = 70m;

    /// <summary>Janelas fora da amostra: uma só poderia ter caído num período atípico.</summary>
    private const int Folds = 4;

    public static async Task<int> RunAsync(string[] args)
    {
        var key = args.Length > 1 ? args[1] : StrategyKeys.RegimePullback;
        var baseline = args.Length > 2 && args[2] != "-" ? args[2] : null;
        var timeframe = Enum.TryParse<Timeframe>(args.Length > 3 ? args[3] : "M5", ignoreCase: true, out var tf) ? tf : Timeframe.M5;
        var lookbackDays = args.Length > 4 && int.TryParse(args[4], CultureInfo.InvariantCulture, out var days) ? days : 1200;
        var symbols = new[] { "WIN", "WDO" };

        StrategyDefinition definition;
        try
        {
            definition = StrategyCatalog.Get(key);
            if (baseline is not null)
            {
                StrategyCatalog.Get(baseline);
            }
        }
        catch (Domain.Common.DomainException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddApplication();
        builder.Services.AddInfrastructure(builder.Configuration);
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();

        var comparison = scope.ServiceProvider.GetRequiredService<StrategyComparisonService>();
        var overfitting = scope.ServiceProvider.GetRequiredService<OverfittingService>();
        var options = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<BacktestOptions>>().Value;

        var to = DateOnly.FromDateTime(DateTime.UtcNow);
        var from = to.AddDays(-lookbackDays);
        var intraday = timeframe != Timeframe.D1;
        var keys = baseline is null ? [definition.Key] : new[] { definition.Key, baseline };

        Console.WriteLine($"{definition.Name} ({definition.Key}), {timeframe}, {string.Join(" e ", symbols)}");
        Console.WriteLine($"Período pedido: {from:dd/MM/yyyy} a {to:dd/MM/yyyy}. "
            + $"{InSamplePercent}% para escolher parâmetros, o resto em {Folds} janelas que a escolha nunca viu.");
        Console.WriteLine($"Custos: {options.FeesPercent}% + R$ {options.FuturesFeePerContract}/contrato, {options.SlippageTicks} tick de slippage. "
            + $"Grade de {definition.Grid().Count()} células.");
        if (baseline is not null)
        {
            Console.WriteLine($"Base de comparação: {StrategyCatalog.Get(baseline).Name} ({baseline}), nos mesmos dados.");
        }

        Console.WriteLine();

        ComparisonResult result;
        try
        {
            result = await comparison.CompareAsync(
                new ComparisonRequest(symbols, from, to, new SimulationSettings(), InSamplePercent, timeframe, intraday, Folds, keys),
                CancellationToken.None);
        }
        catch (Domain.Common.DomainException ex)
        {
            Console.Error.WriteLine($"Nada medido: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"Fora da amostra: {result.OutOfSampleFrom:dd/MM/yyyy} a {result.OutOfSampleTo:dd/MM/yyyy} "
            + $"(dentro da amostra a partir de {result.InSampleFrom:dd/MM/yyyy}).");
        Console.WriteLine();
        // A coluna do CDI fica ao lado do retorno de propósito. O caixa parado rende CDI na simulação, como
        // numa conta remunerada de verdade, então um retorno positivo com expectativa por operação negativa
        // é o CDI pagando mais do que a estratégia perde — e lido sozinho, pareceria vantagem.
        Console.WriteLine("| ativo | estratégia | parâmetros da última janela | operações | profit factor | expectativa/op | ±95% | drawdown | retorno | CDI no período | Sharpe |");
        Console.WriteLine("|---|---|---|--:|--:|--:|--:|--:|--:|--:|--:|");
        foreach (var row in result.Rows.OrderBy(r => r.Symbol).ThenBy(r => r.StrategyKey != definition.Key))
        {
            Console.WriteLine(string.Format(
                PtBr,
                "| {0} | {1} | {2} | {3} | {4} | {5:N2} | {6:N2} | {7:N2}% | {8:N2}% | {9:N2}% | {10:N2} |",
                row.Symbol,
                row.StrategyKey,

                // Os parâmetros da base entram na tabela porque sem eles não se pode dizer POR QUE um
                // número difere do outro: duas estratégias que operaram quantidades diferentes de vezes
                // podem ter escolhido correções de tamanhos diferentes, e aí a diferença não é a hipótese.
                string.Join(", ", row.Parameters.OrderBy(p => p.Key).Select(p => string.Create(PtBr, $"{p.Key}={p.Value:0.##}"))),
                row.OutOfSampleTrades,
                row.OutOfSampleProfitFactor == 0 ? "—" : row.OutOfSampleProfitFactor.ToString("N2", PtBr),
                row.ExpectancyPerTrade,
                row.ExpectancyMargin95,
                row.OutOfSampleMaxDrawdownPercent,
                row.OutOfSampleReturnPercent,
                row.OutOfSampleRiskFreeReturnPercent,
                row.OutOfSampleSharpe));
        }

        foreach (var skipped in result.Skipped)
        {
            Console.WriteLine($"Fora da medição — {skipped}");
        }

        Console.WriteLine();
        Console.WriteLine("### Janelas fora da amostra, uma por uma");
        Console.WriteLine();
        Console.WriteLine("| ativo | janela | parâmetros escolhidos antes dela | operações | retorno |");
        Console.WriteLine("|---|---|---|--:|--:|");
        foreach (var row in result.Rows.Where(r => r.StrategyKey == definition.Key).OrderBy(r => r.Symbol))
        {
            foreach (var fold in row.FoldResults ?? [])
            {
                Console.WriteLine(string.Format(
                    PtBr,
                    "| {0} | {1:dd/MM/yy} a {2:dd/MM/yy} | {3} | {4} | {5:N2}% |",
                    row.Symbol,
                    fold.From,
                    fold.To,
                    string.Join(", ", fold.Parameters.OrderBy(p => p.Key).Select(p => string.Create(PtBr, $"{p.Key}={p.Value:0.##}"))),
                    fold.Trades,
                    fold.ReturnPercent));
            }
        }

        Console.WriteLine();
        Console.WriteLine("### A grade inteira: quanto da melhor célula é escolha");
        Console.WriteLine();

        var pbo = new Dictionary<string, OverfittingReport>(StringComparer.OrdinalIgnoreCase);
        foreach (var symbol in symbols)
        {
            try
            {
                var report = await overfitting.MeasureAsync(
                    new OverfittingRequest(symbol, definition.Key, from, to, new SimulationSettings(), timeframe, intraday),
                    CancellationToken.None);
                pbo[symbol] = report;
                Console.WriteLine($"**{symbol}** — {report.CellCount} células, {report.Months} meses. {report.Verdict}");
                Console.WriteLine();
            }
            catch (Domain.Common.DomainException ex)
            {
                Console.WriteLine($"**{symbol}** — não medido: {ex.Message}");
                Console.WriteLine();
            }
        }

        Console.WriteLine("### Os cinco critérios");
        Console.WriteLine();
        var approved = 0;
        foreach (var symbol in symbols)
        {
            var row = result.Rows.FirstOrDefault(r => r.Symbol == symbol && r.StrategyKey == definition.Key);
            if (row is null)
            {
                Console.WriteLine($"**{symbol}** — sem linha medida: reprovado por falta de evidência, não por evidência contrária.");
                Console.WriteLine();
                continue;
            }

            var reference = baseline is null
                ? null
                : result.Rows.FirstOrDefault(r => r.Symbol == symbol && r.StrategyKey == baseline);
            var report = pbo.GetValueOrDefault(symbol);
            var checks = new List<(string Criterion, bool? Passed, string Detail)>
            {
                ("profit factor > 1 com custos, fora da amostra",
                    row.OutOfSampleTrades == 0 ? null : row.OutOfSampleProfitFactor > 1m,
                    row.OutOfSampleTrades == 0 ? "não operou fora da amostra" : string.Create(PtBr, $"{row.OutOfSampleProfitFactor:N2} em {row.OutOfSampleTrades} operações")),
                ("PBO < 0,5 na grade inteira",
                    report?.Overfitting is null ? null : report.Overfitting.ProbabilityOfOverfitting < 0.5,
                    report?.Overfitting is null ? "não medido" : string.Create(PtBr, $"{report.Overfitting.ProbabilityOfOverfitting:N3}")),
                ("Sharpe observado acima do limiar do acaso",
                    report?.DeflatedSharpe is null ? null : report.DeflatedSharpe.ObservedSharpe > report.DeflatedSharpe.ChanceThreshold,
                    report?.DeflatedSharpe is null ? "não medido" : string.Create(PtBr, $"{report.DeflatedSharpe.ObservedSharpe:N4} contra {report.DeflatedSharpe.ChanceThreshold:N4}")),
                ("expectativa com margem de 95% que não cruza o zero",
                    row.OutOfSampleTrades == 0 ? null : row.ExpectancyPerTrade - row.ExpectancyMargin95 > 0m,
                    row.OutOfSampleTrades == 0 ? "não operou fora da amostra" : string.Create(PtBr, $"{row.ExpectancyPerTrade:N2} ± {row.ExpectancyMargin95:N2}")),
                ("drawdown não pior que o da base",
                    reference is null ? null : row.OutOfSampleMaxDrawdownPercent <= reference.OutOfSampleMaxDrawdownPercent,
                    reference is null
                        ? "sem base de comparação"
                        : string.Create(PtBr, $"{row.OutOfSampleMaxDrawdownPercent:N2}% contra {reference.OutOfSampleMaxDrawdownPercent:N2}%")),
            };

            Console.WriteLine($"**{symbol}**");
            Console.WriteLine();
            foreach (var (criterion, passed, detail) in checks)
            {
                var mark = passed switch { true => "passa", false => "REPROVA", _ => "sem medida" };
                Console.WriteLine($"- [{mark}] {criterion} — {detail}");
            }

            var all = checks.All(c => c.Passed == true);
            if (all)
            {
                approved++;
            }

            Console.WriteLine();
            Console.WriteLine(all
                ? $"{symbol}: passou nos cinco. Isso autoriza o próximo passo da validação, não operar."
                : $"{symbol}: **não passou**. {string.Join(" ", checks.Where(c => c.Passed != true).Select(c => c.Criterion + "."))}");
            Console.WriteLine();
        }

        Console.WriteLine(approved == symbols.Length
            ? $"**{definition.Key} passou nos cinco critérios nos {symbols.Length} ativos.** O que isso autoriza é medir mais — nunca ligar."
            : $"**{definition.Key} não passou** nos {symbols.Length} ativos ({approved} de {symbols.Length}). A hipótese não se sustenta como está.");
        Console.WriteLine($"Experimentos gravados: comparação {result.ExperimentId}"
            + string.Concat(pbo.Select(p => $", PBO {p.Key} {p.Value.ExperimentId}")));
        return 0;
    }
}

using Microsoft.Extensions.Logging;
using RoboB3.Application.Abstractions;
using RoboB3.Domain.MarketData;

namespace RoboB3.Application.Paper;

/// <summary>
/// Grava barras intradiárias vindas do MT5 (futuros em M5 e os tempos gráficos das alocações),
/// para backtest de day trade e para o aquecimento dos indicadores.
/// </summary>
public sealed partial class IntradayIngestionService(
    IMarketDataFeed feed,
    IAssetRepository assets,
    ICandleRepository candles,
    IStrategyAssignmentRepository assignments,
    ILogger<IntradayIngestionService> logger)
{
    public const int InitialBars = 20_000;
    public const int IncrementalBars = 600;

    /// <summary>
    /// Tempos gráficos coletados para todo futuro, independentemente de haver alocação neles.
    ///
    /// <para>M5 é o que o robô opera hoje. M15 e M1 existem para a hipótese de três tempos gráficos com
    /// papéis distintos (M15 regime, M5 formação, M1 gatilho): sem a série gravada não há o que medir, e
    /// histórico intradiário não se recupera depois — o MetaTrader entrega o que o terminal baixou, então
    /// a janela só encolhe com o tempo. Coletar não é operar: nenhuma estratégia passa a usar M1 por isso.</para>
    /// </summary>
    public static readonly Timeframe[] FutureTimeframes = [Timeframe.M1, Timeframe.M5, Timeframe.M15];

    /// <summary>
    /// Teto do que o MetaTrader entrega de uma vez em M5. Acima disso ele devolve vazio em vez do que tem.
    /// </summary>
    public const int MaxBackfillBars = 90_000;

    public async Task<int> IngestAsync(CancellationToken cancellationToken) =>
        await IngestAsync(backfillBars: null, cancellationToken);

    /// <param name="backfillBars">
    /// Quantas barras buscar, ignorando o que já está gravado. Serve para alongar o histórico de uma vez;
    /// as barras repetidas são absorvidas pela gravação, que atualiza em vez de duplicar.
    /// </param>
    public async Task<int> IngestAsync(int? backfillBars, CancellationToken cancellationToken)
    {
        if (!(await feed.GetStatusAsync(cancellationToken)).Connected)
        {
            return 0;
        }

        var all = (await assets.ListAsync(onlyActive: true, cancellationToken)).ToDictionary(a => a.Symbol);
        var targets = all.Values.Where(a => a.IsFuture).SelectMany(a => FutureTimeframes.Select(tf => (a.Symbol, tf)))
            .Concat((await assignments.ListAsync(cancellationToken)).Where(a => a.Timeframe != Timeframe.D1).Select(a => (a.Symbol, a.Timeframe)))
            .Distinct();

        var saved = 0;
        foreach (var (symbol, timeframe) in targets)
        {
            if (!all.TryGetValue(symbol, out var asset))
            {
                continue;
            }

            try
            {
                var last = backfillBars is null ? await candles.GetLastOpenTimeAsync(symbol, timeframe, cancellationToken) : null;
                var bars = backfillBars is { } requested
                    ? Math.Clamp(requested, IncrementalBars, MaxBackfillBars)
                    : last is null ? InitialBars : IncrementalBars;
                var history = await feed.GetHistoryAsync(asset, timeframe, bars, cancellationToken);
                saved += await candles.UpsertAsync(history, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                LogFailed(symbol, timeframe, ex.Message);
            }
        }

        return saved;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Falha ao gravar barras {Timeframe} de {Symbol}: {Reason}")]
    private partial void LogFailed(string symbol, Timeframe timeframe, string reason);
}

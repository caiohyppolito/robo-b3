using RoboB3.Domain.Analysis;
using RoboB3.Domain.Backtesting;
using RoboB3.Domain.MarketData;

namespace RoboB3.Domain.Signals;

/// <summary>
/// Prazos da reconstrução. O tamanho é 1 de propósito: a nota de uma fonte não pode depender do
/// nosso patrimônio, e com corretagem zero os custos da Clear são proporcionais ao tamanho, então
/// o resultado por unidade não muda de escala.
/// </summary>
public sealed record SignalVerificationSettings(int MaxBarsToTrigger = 12, int MaxBarsToHold = 120, int Quantity = 1);

/// <summary>
/// Reconstrói no histórico o que teria acontecido com um sinal anunciado.
///
/// <para>Três regras não se negociam aqui:</para>
/// <list type="number">
/// <item><description>nada de informação futura: só barras que começaram depois da publicação;</description></item>
/// <item><description>stop e alvo na mesma barra contam como stop, e a operação fica marcada como
/// ambígua — a mesma convenção do <see cref="BacktestEngine"/>, para o número ser comparável;</description></item>
/// <item><description>sinal que não foi alcançado entra na conta como não executado, não desaparece.
/// Fonte que anuncia muito e é alcançada pouco tem resultado anunciado inflado.</description></item>
/// </list>
/// </summary>
public static class SignalVerifier
{
    public static SignalOutcome Verify(
        ParsedSignal signal,
        IReadOnlyList<Bar> bars,
        InstrumentSpec instrument,
        CostModel costs,
        SignalVerificationSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(bars);
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(costs);
        settings ??= new SignalVerificationSettings();

        var usable = Usable(signal, bars);
        var buy = signal.Direction == SignalDirection.Buy;
        var tick = instrument.TickSize;
        var quantity = Math.Max(1, settings.Quantity);

        var entryIndex = -1;
        var limit = Math.Min(usable.Count, settings.MaxBarsToTrigger);
        for (var i = 0; i < limit; i++)
        {
            if (usable[i].Low <= signal.Entry && signal.Entry <= usable[i].High)
            {
                entryIndex = i;
                break;
            }
        }

        if (entryIndex < 0)
        {
            return NotTriggered(signal, settings);
        }

        var entryBar = usable[entryIndex];
        var entryFill = costs.Fill(signal.Entry, buy, tick);
        var entryCost = costs.OrderCost(entryFill * instrument.Multiplier * quantity, quantity, instrument.IsFuture);

        var held = Math.Min(usable.Count - entryIndex, settings.MaxBarsToHold);
        for (var i = entryIndex; i < entryIndex + held; i++)
        {
            var bar = usable[i];
            var hitStop = buy ? bar.Low <= signal.Stop : bar.High >= signal.Stop;
            var hitTarget = buy ? bar.High >= signal.FirstTarget : bar.Low <= signal.FirstTarget;
            if (!hitStop && !hitTarget)
            {
                continue;
            }

            // Dentro da barra não se sabe a ordem dos preços. Contar o stop é a leitura pessimista, e
            // é a que o motor usa: sem isso, toda barra grande viraria um acerto.
            var kind = hitStop ? SignalResultKind.Stop : SignalResultKind.Target;
            var exitPrice = hitStop ? signal.Stop : signal.FirstTarget;
            return Close(signal, settings, instrument, costs, kind, hitStop && hitTarget,
                entryBar, entryFill, entryCost, bar, exitPrice, i - entryIndex + 1);
        }

        var last = usable[entryIndex + held - 1];
        return Close(signal, settings, instrument, costs, SignalResultKind.OpenAtDeadline, false,
            entryBar, entryFill, entryCost, last, last.Close, held);
    }

    public static IReadOnlyList<SignalOutcome> VerifyAll(
        IEnumerable<ParsedSignal> signals,
        IReadOnlyList<Bar> bars,
        InstrumentSpec instrument,
        CostModel costs,
        SignalVerificationSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(signals);
        return signals.Select(s => Verify(s, bars, instrument, costs, settings)).ToList();
    }

    /// <summary>
    /// Barras que o sinal poderia ter usado. Intradiário: a barra tem de começar depois da publicação,
    /// porque uma barra já em curso pode ter tocado a entrada antes de o sinal existir. Diário: só do
    /// pregão seguinte, como o robô, que decide no fechamento e executa na abertura.
    /// </summary>
    private static List<Bar> Usable(ParsedSignal signal, IReadOnlyList<Bar> bars)
    {
        var tradingDate = B3Calendar.TradingDate(signal.PublishedAt);
        return bars
            .Where(b => b.Time is { } time ? time >= signal.PublishedAt : b.Date > tradingDate)
            .OrderBy(b => b.Time ?? new DateTimeOffset(b.Date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero))
            .ToList();
    }

    private static SignalOutcome NotTriggered(ParsedSignal signal, SignalVerificationSettings settings) =>
        new(signal, SignalResultKind.NotTriggered, ResultBasis.Simulated, Math.Max(1, settings.Quantity),
            null, null, null, null, 0m, 0m, 0m, 0m, 0, false);

    private static SignalOutcome Close(
        ParsedSignal signal,
        SignalVerificationSettings settings,
        InstrumentSpec instrument,
        CostModel costs,
        SignalResultKind kind,
        bool ambiguous,
        Bar entryBar,
        decimal entryFill,
        decimal entryCost,
        Bar exitBar,
        decimal exitPrice,
        int barsHeld)
    {
        var buy = signal.Direction == SignalDirection.Buy;
        var quantity = Math.Max(1, settings.Quantity);
        var exitFill = costs.Fill(exitPrice, !buy, instrument.TickSize);
        var exitCost = costs.OrderCost(exitFill * instrument.Multiplier * quantity, quantity, instrument.IsFuture);

        var move = buy ? exitFill - entryFill : entryFill - exitFill;
        var gross = move * instrument.Multiplier * quantity;
        var total = entryCost + exitCost;
        var net = gross - total;
        var risk = signal.RiskPerUnit * instrument.Multiplier * quantity;

        return new SignalOutcome(
            signal,
            kind,
            ResultBasis.Simulated,
            quantity,
            Stamp(entryBar),
            entryFill,
            Stamp(exitBar),
            exitFill,
            Math.Round(gross, 2),
            Math.Round(total, 2),
            Math.Round(net, 2),
            risk == 0m ? 0m : Math.Round(net / risk, 3),
            barsHeld,
            ambiguous);
    }

    private static DateTimeOffset Stamp(Bar bar) =>
        bar.Time ?? new DateTimeOffset(bar.Date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}

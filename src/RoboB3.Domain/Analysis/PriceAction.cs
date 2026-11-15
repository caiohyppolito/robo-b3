namespace RoboB3.Domain.Analysis;

/// <summary>
/// Padrões de barras, sem indicador no meio: a correção que interrompe uma tendência e o extremo dela.
/// Ficam aqui, e não dentro de uma estratégia, porque mais de uma usa a mesma definição — e duas cópias
/// da mesma regra viram duas regras diferentes no primeiro ajuste.
/// </summary>
public static class PriceAction
{
    /// <summary>
    /// As últimas <paramref name="bars"/> barras formam uma sequência de máximas <b>e</b> mínimas menores
    /// (<paramref name="down"/>) ou maiores: a correção. Exige as duas condições em cada barra — só a
    /// máxima menor acontece em barra de indecisão, sem correção nenhuma.
    /// </summary>
    public static bool IsSequence(History history, int bars, bool down)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bars);
        if (!history.Has(bars + 1))
        {
            return false;
        }

        for (var i = 0; i < bars; i++)
        {
            var bar = history[i];
            var previous = history[i + 1];
            var ok = down
                ? bar.High < previous.High && bar.Low < previous.Low
                : bar.High > previous.High && bar.Low > previous.Low;
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Mínima (ou máxima) das últimas <paramref name="bars"/> barras, incluindo a atual.</summary>
    public static decimal Extreme(History history, int bars, bool low)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bars);
        var value = low ? history[0].Low : history[0].High;
        for (var i = 1; i < bars && i < history.Count; i++)
        {
            value = low ? Math.Min(value, history[i].Low) : Math.Max(value, history[i].High);
        }

        return value;
    }
}

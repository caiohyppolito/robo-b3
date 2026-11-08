namespace RoboB3.Domain.Learning;

/// <summary>O que a IA tenta prever em cada sinal. Muda o rótulo das operações, não as variáveis.</summary>
public enum LearningTarget
{
    /// <summary>
    /// A operação terminou com lucro líquido. Junta no mesmo rótulo o stop, o alvo e o encerramento do dia:
    /// uma operação zerada no fim do pregão com um centavo de lucro vale tanto quanto um alvo atingido.
    /// </summary>
    Lucro = 1,

    /// <summary>
    /// O preço andou mais a favor do que contra antes da saída (excursão favorável maior que a adversa).
    /// É a pergunta que o filtro precisa responder — "essa entrada vai me dar espaço antes de me machucar?" —
    /// e não depende do stop e do alvo escolhidos, então vale para qualquer estratégia.
    /// </summary>
    ExcursaoFavoravel = 2,

    /// <summary>
    /// A operação saiu no alvo, e não no stop. Só existe em estratégias que definem alvo; nas outras,
    /// nenhuma operação seria positiva e não haveria o que aprender.
    /// </summary>
    AlvoAntesDoStop = 3,
}

/// <summary>Traduz o resultado de uma operação no rótulo que a IA vai aprender.</summary>
public static class TradeOutcome
{
    /// <summary>Saída no alvo, como o motor de backtest a registra.</summary>
    public const string TargetExitReason = "alvo";

    /// <returns>
    /// Nulo quando a operação não responde à pergunta — por exemplo, sem excursão registrada. Essas
    /// operações ficam de fora do treino em vez de entrarem com um rótulo inventado.
    /// </returns>
    public static bool? IsWin(LearningTarget target, decimal netProfit, string? exitReason, decimal? mae, decimal? mfe) =>
        target switch
        {
            LearningTarget.Lucro => netProfit > 0,
            LearningTarget.AlvoAntesDoStop => exitReason is null
                ? null
                : string.Equals(exitReason, TargetExitReason, StringComparison.OrdinalIgnoreCase),
            LearningTarget.ExcursaoFavoravel => mae is { } a && mfe is { } f ? Math.Abs(f) > Math.Abs(a) : null,
            _ => null,
        };
}

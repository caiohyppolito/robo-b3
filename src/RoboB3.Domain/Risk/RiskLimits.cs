using RoboB3.Domain.Common;

namespace RoboB3.Domain.Risk;

/// <summary>
/// Limites de risco configuráveis. Valores percentuais são relativos ao patrimônio (0–100).
/// </summary>
public sealed record RiskLimits
{
    /// <param name="maxAggregateRiskPercent">
    /// Soma do risco ATUAL das posições abertas, em % do patrimônio. 100 desliga a checagem.
    /// </param>
    /// <param name="maxCorrelatedRiskPercent">
    /// Fatia do teto agregado que um mesmo ativo e direção pode ocupar, em %. 100 desliga o sub-teto.
    /// </param>
    public RiskLimits(
        decimal maxDailyLossPercent,
        decimal maxDrawdownPercent,
        decimal maxPositionPercentPerAsset,
        int maxOpenPositions,
        int maxFuturesContracts,
        decimal maxAggregateRiskPercent = 100m,
        decimal maxCorrelatedRiskPercent = 100m)
    {
        MaxDailyLossPercent = Guard.Percentage(maxDailyLossPercent, nameof(maxDailyLossPercent));
        MaxDrawdownPercent = Guard.Percentage(maxDrawdownPercent, nameof(maxDrawdownPercent));
        MaxPositionPercentPerAsset = Guard.Percentage(maxPositionPercentPerAsset, nameof(maxPositionPercentPerAsset));
        MaxOpenPositions = Guard.Positive(maxOpenPositions, nameof(maxOpenPositions));
        MaxFuturesContracts = Guard.Positive(maxFuturesContracts, nameof(maxFuturesContracts));
        MaxAggregateRiskPercent = Guard.Percentage(maxAggregateRiskPercent, nameof(maxAggregateRiskPercent));
        MaxCorrelatedRiskPercent = Guard.Percentage(maxCorrelatedRiskPercent, nameof(maxCorrelatedRiskPercent));

        if (MaxDailyLossPercent > MaxDrawdownPercent)
        {
            throw new DomainException("A perda diária máxima não pode ser maior que o drawdown máximo.");
        }
    }

    /// <summary>Perda máxima no dia, em % do patrimônio de abertura, antes de travar o robô.</summary>
    public decimal MaxDailyLossPercent { get; }

    /// <summary>Queda máxima a partir do pico de patrimônio antes de travar o robô.</summary>
    public decimal MaxDrawdownPercent { get; }

    /// <summary>Exposição máxima em um único ativo à vista, em % do patrimônio.</summary>
    public decimal MaxPositionPercentPerAsset { get; }

    public int MaxOpenPositions { get; }

    /// <summary>Número máximo de contratos futuros (WIN/WDO) em aberto somados.</summary>
    public int MaxFuturesContracts { get; }

    /// <summary>
    /// Teto da soma do risco ATUAL de todas as posições abertas, em % do patrimônio.
    ///
    /// <para>Atual e não inicial: conforme o stop sobe, a posição para de pesar no orçamento, e com o stop
    /// acima da entrada ela pesa zero. Medido pelo risco inicial, o teto bloquearia entrada nova por causa
    /// de posição que já não arrisca nada.</para>
    ///
    /// <para>É este, e não o risco por operação, o controle que importa: cinco posições de 1% na mesma
    /// direção não são cinco riscos independentes de 1%, são uma posição 5x, e um único movimento contrário
    /// acerta todas.</para>
    ///
    /// <para>100 desliga a checagem — é o valor para quem constrói limites avulsos (backtest de um ativo,
    /// treino da IA), onde não há carteira a somar.</para>
    /// </summary>
    public decimal MaxAggregateRiskPercent { get; }

    /// <summary>
    /// Quanto do teto agregado um mesmo par (ativo, direção) pode ocupar, em %. É a trava da correlação:
    /// três compras de WIN são a mesma aposta três vezes. 100 desliga o sub-teto.
    /// </summary>
    public decimal MaxCorrelatedRiskPercent { get; }

    /// <summary>
    /// Padrão conservador para começar. O teto agregado de 3% conversa com a perda diária de 2%: duas
    /// posições no stop já encostam no limite do dia, e uma terceira entrada simultânea só cabe se o stop
    /// das anteriores já tiver subido.
    /// </summary>
    public static RiskLimits Default { get; } = new(
        maxDailyLossPercent: 2m,
        maxDrawdownPercent: 15m,
        maxPositionPercentPerAsset: 20m,
        maxOpenPositions: 5,
        maxFuturesContracts: 2,
        maxAggregateRiskPercent: 3m,
        maxCorrelatedRiskPercent: 60m);
}

using System.ComponentModel.DataAnnotations;
using RoboB3.Domain.Backtesting;
using RoboB3.Domain.Risk;

namespace RoboB3.Application.Backtesting;

/// <summary>
/// Proteção da posição aberta (seção "Backtest:Protection"). O mesmo objeto alimenta o backtest e o robô:
/// se a regra que sobe o stop fosse configurada em dois lugares, o backtest deixaria de reproduzir o robô.
/// </summary>
public sealed class ProtectionOptions
{
    /// <summary>
    /// Como medir a distância de acompanhamento: Off, Atr ou Percent. Vem <b>Off</b>: os outros valores já
    /// são o conjunto medido (<see cref="ProtectionSettings.Candidate"/>), então trocar só isto por "Atr"
    /// liga exatamente a configuração que as tabelas de docs/PROTECAO_DA_POSICAO.md mediram.
    /// </summary>
    public TrailMode Mode { get; set; } = TrailMode.Off;

    [Range(0.1, 10)]
    public decimal ActivateAtR { get; set; } = ProtectionSettings.Candidate.ActivateAtR;

    [Range(0.1, 20)]
    public decimal AtrMultiple { get; set; } = ProtectionSettings.Candidate.AtrMultiple;

    [Range(2, 200)]
    public int AtrPeriod { get; set; } = ProtectionSettings.Candidate.AtrPeriod;

    [Range(0.01, 100)]
    public decimal PercentOfPrice { get; set; } = ProtectionSettings.Candidate.PercentOfPrice;

    [Range(0.01, 1)]
    public decimal MinStepFraction { get; set; } = ProtectionSettings.Candidate.MinStepFraction;

    /// <summary>Avanço em R que leva o stop ao empate. Vazio desliga o empate.</summary>
    [Range(0.1, 10)]
    public decimal? BreakevenAtR { get; set; } = ProtectionSettings.Candidate.BreakevenAtR;

    public bool CoverCostsAtBreakeven { get; set; } = ProtectionSettings.Candidate.CoverCostsAtBreakeven;

    public ProtectionSettings ToDomain() => new(
        Mode,
        ActivateAtR,
        AtrMultiple,
        AtrPeriod,
        PercentOfPrice,
        MinStepFraction,
        BreakevenAtR,
        CoverCostsAtBreakeven);
}

/// <summary>Padrões de backtest (seção "Backtest" da configuração).</summary>
public sealed class BacktestOptions
{
    public const string SectionName = "Backtest";

    /// <summary>CDI anual aproximado. Ajuste para a taxa vigente.</summary>
    [Range(0, 100)]
    public decimal RiskFreeRatePercent { get; set; } = 10m;

    [Range(0, 1000)]
    public decimal BrokeragePerOrder { get; set; } = CostModel.Default.BrokeragePerOrder;

    [Range(0, 5)]
    public decimal FeesPercent { get; set; } = CostModel.Default.FeesPercent;

    [Range(0, 5)]
    public decimal SlippageTicks { get; set; } = CostModel.Default.SlippageTicks;

    [Range(0, 100)]
    public decimal FuturesFeePerContract { get; set; } = CostModel.Default.FuturesFeePerContract;

    /// <summary>Validado na construção do registro de domínio (<see cref="ProtectionOptions.ToDomain"/>).</summary>
    public ProtectionOptions Protection { get; set; } = new();

    public CostModel Costs() => new(BrokeragePerOrder, FeesPercent, SlippageTicks, FuturesFeePerContract);
}

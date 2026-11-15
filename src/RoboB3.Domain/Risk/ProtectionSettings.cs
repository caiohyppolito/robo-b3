using RoboB3.Domain.Common;

namespace RoboB3.Domain.Risk;

/// <summary>Como a distância de acompanhamento do stop é medida.</summary>
public enum TrailMode
{
    /// <summary>Sem acompanhamento: o stop só se move se a própria estratégia apertar.</summary>
    Off = 0,

    /// <summary>Múltiplos de ATR: a distância acompanha a volatilidade do ativo.</summary>
    Atr = 1,

    /// <summary>Percentual do preço: não depende de indicador nenhum.</summary>
    Percent = 2,
}

/// <summary>
/// Parâmetros da proteção da posição aberta: quando o stop começa a subir, a que distância ele segue
/// o preço e qual o menor passo que vale uma alteração na corretora.
///
/// <para>Versionado de propósito. A versão fica gravada na posição, e não lida da configuração na hora
/// de usar: mudar um parâmetro hoje não pode mover o stop de uma posição aberta ontem sem que o extrato
/// explique por quê.</para>
/// </summary>
public sealed record ProtectionSettings
{
    public const string CurrentVersion = "protecao-trailing-1";

    /// <param name="mode">Como medir a distância de acompanhamento.</param>
    /// <param name="activateAtR">Avanço favorável, em múltiplos do risco inicial (R), que liga o acompanhamento.</param>
    /// <param name="atrMultiple">Distância em ATRs, no modo <see cref="TrailMode.Atr"/>.</param>
    /// <param name="atrPeriod">Período do ATR que mede a distância.</param>
    /// <param name="percentOfPrice">Distância em % do preço, no modo <see cref="TrailMode.Percent"/>.</param>
    /// <param name="minStepFraction">Fração da distância que um stop novo precisa ganhar para valer uma ordem de alteração.</param>
    /// <param name="breakevenAtR">Avanço, em R, a partir do qual o stop vai para o empate. Nulo desliga o empate.</param>
    /// <param name="coverCostsAtBreakeven">No empate, o stop cobre os custos de ida e volta em vez de ficar no preço de entrada.</param>
    /// <param name="version">Identificação da regra, gravada em cada posição.</param>
    public ProtectionSettings(
        TrailMode mode = TrailMode.Off,
        decimal activateAtR = 1m,
        decimal atrMultiple = 2m,
        int atrPeriod = 14,
        decimal percentOfPrice = 0.30m,
        decimal minStepFraction = 0.125m,
        decimal? breakevenAtR = null,
        bool coverCostsAtBreakeven = true,
        string version = CurrentVersion)
    {
        Mode = mode;
        ActivateAtR = Guard.Positive(activateAtR, nameof(activateAtR));
        AtrMultiple = Guard.Positive(atrMultiple, nameof(atrMultiple));
        AtrPeriod = atrPeriod >= 2 ? atrPeriod : throw new DomainException("O período do ATR precisa ser pelo menos 2.");
        PercentOfPrice = Guard.Percentage(percentOfPrice, nameof(percentOfPrice));
        MinStepFraction = minStepFraction is > 0 and <= 1m
            ? minStepFraction
            : throw new DomainException("O passo mínimo precisa ser uma fração da distância, entre 0 (exclusivo) e 1.");
        BreakevenAtR = breakevenAtR is null ? null : Guard.Positive(breakevenAtR.Value, nameof(breakevenAtR));
        CoverCostsAtBreakeven = coverCostsAtBreakeven;
        Version = Guard.NotBlank(version, nameof(version));
    }

    public TrailMode Mode { get; }

    public decimal ActivateAtR { get; }

    public decimal AtrMultiple { get; }

    public int AtrPeriod { get; }

    public decimal PercentOfPrice { get; }

    public decimal MinStepFraction { get; }

    public decimal? BreakevenAtR { get; }

    public bool CoverCostsAtBreakeven { get; }

    public string Version { get; }

    /// <summary>Há alguma proteção a aplicar: acompanhamento, empate, ou os dois.</summary>
    public bool IsEnabled => Mode != TrailMode.Off || BreakevenAtR is not null;

    /// <summary>
    /// Nada é aplicado: o stop fica onde a estratégia o colocou.
    ///
    /// <para><b>É o padrão do projeto</b>, e o motivo está em <see cref="Candidate"/>: a medição não
    /// sustenta ligar. A regra existe, está testada e sobe num parâmetro — mas ligada por padrão ela
    /// mudaria o comportamento do robô com base em diferença que não passa da margem de erro.</para>
    /// </summary>
    public static ProtectionSettings Disabled { get; } = new();

    /// <summary>
    /// O conjunto de parâmetros medido, para quem decidir ligar: acompanhamento a partir de 1 R, a 2 ATRs
    /// de distância, passo mínimo de 1/8 da distância — e <b>empate desligado</b>.
    ///
    /// <para><b>Não é o padrão.</b> Nos 3 anos de WIN e WDO em M5 do banco, nenhuma diferença de
    /// expectativa sobreviveu à margem de 95%, e no WDO o <c>level-breakout</c> piorou de +2,0% para
    /// −8,0% de retorno. O projeto irmão (InvestBot) mediu trailing stop no seu próprio histórico e o
    /// recusou: subia o acerto de 23,2% para 33,3% e derrubava o resultado 44% fora da amostra — vendia a
    /// cauda para comprar acerto. A medição daqui reproduz o mecanismo (perda média menor, ganho médio
    /// menor), e por isso ligar é decisão com evidência por estratégia, não padrão.</para>
    ///
    /// <para>O que a regra entrega sempre, e isso é mecânico: perda média menor nos oito casos medidos, e
    /// no <c>level-breakout</c> do WIN drawdown de 6,1% para 4,6%.</para>
    ///
    /// <para>ATR (e não percentual) porque este projeto lê candle: o copy-exness, de onde a ideia veio,
    /// não lia, e por isso ficou no percentual.</para>
    ///
    /// <para>O empate vem desligado por medição, não por gosto. Nos 3 anos de WIN M5 do banco
    /// (16/11/2023–15/11/2026), empate em 1 R derruba o acerto em 6 a 8 pontos percentuais sem melhorar a
    /// expectativa: no <c>ema-vwap</c> o acerto cai de 28,5% para 22,5% e a expectativa fica igual
    /// (−9,93 para −10,03 por operação); no <c>dunnigan-pullback</c>, de 28,0% para 21,0%. A razão é
    /// geométrica: essas estratégias têm alvo curto, e um stop no empate executa antes do alvo com
    /// frequência. Só o acompanhamento, sem empate, foi o que melhorou algo de verdade — no
    /// <c>level-breakout</c> a expectativa foi de −9,05 para −6,45 e o drawdown de 6,1% para 4,6%.</para>
    ///
    /// <para>Nenhuma dessas configurações torna estratégia alguma lucrativa: todas seguem com profit factor
    /// abaixo de 1. Medir com <c>dotnet run --project src/RoboB3.Api -- comparar-protecao</c>.</para>
    /// </summary>
    public static ProtectionSettings Candidate { get; } = new(
        mode: TrailMode.Atr,
        activateAtR: 1m,
        atrMultiple: 2m,
        atrPeriod: 14,
        minStepFraction: 0.125m,
        breakevenAtR: null);
}

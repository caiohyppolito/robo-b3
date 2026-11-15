using RoboB3.Domain.Common;
using RoboB3.Domain.Execution;
using RoboB3.Domain.Learning;
using RoboB3.Domain.Strategies;

namespace RoboB3.Domain.Paper;

/// <summary>Posição aberta na conta simulada.</summary>
public sealed class PaperPosition
{
    private PaperPosition()
    {
        Symbol = string.Empty;
        ContractSymbol = string.Empty;
        StrategyKey = string.Empty;
        Features = [];
    }

    internal PaperPosition(
        Guid? assignmentId,
        string symbol,
        string contractSymbol,
        string strategyKey,
        PositionDirection direction,
        int quantity,
        decimal entryPrice,
        decimal? stop,
        decimal multiplier,
        bool isFuture,
        decimal entryCost,
        FeatureVector? features,
        double? probability,
        DateTimeOffset entryTime,
        ExecutionMode mode = ExecutionMode.Paper,
        long? brokerTicket = null,
        decimal? targetPrice = null)
    {
        TargetPrice = targetPrice;
        if (direction == PositionDirection.Flat)
        {
            throw new DomainException("Posição precisa ser comprada ou vendida.");
        }

        Id = Guid.NewGuid();
        AssignmentId = assignmentId;
        Symbol = Guard.NotBlank(symbol, nameof(symbol)).ToUpperInvariant();
        ContractSymbol = Guard.NotBlank(contractSymbol, nameof(contractSymbol)).ToUpperInvariant();
        StrategyKey = strategyKey;
        Direction = direction;
        Quantity = Guard.Positive(quantity, nameof(quantity));
        EntryPrice = Guard.Positive(entryPrice, nameof(entryPrice));
        Stop = stop;
        RiskPerUnit = stop is { } initial ? Math.Abs(EntryPrice - initial) : 0m;
        Multiplier = Guard.Positive(multiplier, nameof(multiplier));
        IsFuture = isFuture;
        EntryCost = entryCost;
        Features = features?.Values.ToList() ?? [];
        Probability = probability;
        EntryTime = entryTime;
        MarkPrice = entryPrice;
        MarkTime = entryTime;
        Mode = mode;
        BrokerTicket = brokerTicket;
    }

    public Guid Id { get; private set; }

    public Guid? AssignmentId { get; private set; }

    public ExecutionMode Mode { get; private set; } = ExecutionMode.Paper;

    /// <summary>Ticket da posição no MetaTrader 5 (modos com corretora).</summary>
    public long? BrokerTicket { get; private set; }

    /// <summary>Ativo no cadastro (ex.: WIN).</summary>
    public string Symbol { get; private set; }

    /// <summary>Símbolo negociado na corretora (ex.: WINZ26).</summary>
    public string ContractSymbol { get; private set; }

    public string StrategyKey { get; private set; }

    public PositionDirection Direction { get; private set; }

    public int Quantity { get; private set; }

    public decimal EntryPrice { get; private set; }

    public decimal? Stop { get; private set; }

    /// <summary>
    /// R: distância entre a entrada efetiva e o stop INICIAL aceito. Fica guardado porque o stop se move e
    /// o risco inicial é a régua de tudo — ativação do acompanhamento, empate e múltiplos de R no extrato.
    /// Zero quando a entrada não teve stop.
    /// </summary>
    public decimal RiskPerUnit { get; private set; }

    /// <summary>Versão da regra de proteção que moveu o stop desta posição, quando alguma moveu.</summary>
    public string? ProtectionVersion { get; private set; }

    /// <summary>Alvo de lucro (preço), quando a estratégia define um.</summary>
    public decimal? TargetPrice { get; private set; }

    public decimal Multiplier { get; private set; }

    public bool IsFuture { get; private set; }

    public decimal EntryCost { get; private set; }

    public IReadOnlyList<float> Features { get; private set; }

    public double? Probability { get; private set; }

    public DateTimeOffset EntryTime { get; private set; }

    public int BarsHeld { get; private set; }

    /// <summary>Último preço usado para marcar a mercado.</summary>
    public decimal MarkPrice { get; private set; }

    public DateTimeOffset MarkTime { get; private set; }

    public decimal UnrealizedProfit => (MarkPrice - EntryPrice) * Quantity * Multiplier * (int)Direction;

    public decimal Notional => MarkPrice * Quantity * Multiplier;

    /// <summary>Maior ganho em aberto já visto, em pontos/preço (MFE).</summary>
    public decimal MaxFavorable { get; private set; }

    /// <summary>Maior perda em aberto já vista, em pontos/preço, como número positivo (MAE).</summary>
    public decimal MaxAdverse { get; private set; }

    /// <summary>Melhor preço visto desde a entrada; nunca pior que a própria entrada.</summary>
    public decimal ExtremePrice => EntryPrice + ((int)Direction * MaxFavorable);

    public void UpdateMark(decimal price, DateTimeOffset time)
    {
        MarkPrice = Guard.Positive(price, nameof(price));
        MarkTime = time;
        var move = (price - EntryPrice) * (int)Direction;
        MaxFavorable = Math.Max(MaxFavorable, move);
        MaxAdverse = Math.Max(MaxAdverse, -move);
    }

    /// <summary>
    /// Registra a excursão de uma barra FECHADA (máxima e mínima), como o backtest faz.
    ///
    /// <para>Sem isto o extremo vinha só das cotações amostradas a cada ciclo, que passam longe da máxima
    /// real da barra. O acompanhamento do stop no robô ficaria mais frouxo que no backtest — a mesma regra
    /// com dados piores — e o MAE/MFE do diário, que treina a IA, ficaria subestimado.</para>
    /// </summary>
    public void TrackBar(decimal high, decimal low)
    {
        var favorable = Direction == PositionDirection.Long ? high - EntryPrice : EntryPrice - low;
        var adverse = Direction == PositionDirection.Long ? EntryPrice - low : high - EntryPrice;
        MaxFavorable = Math.Max(MaxFavorable, favorable);
        MaxAdverse = Math.Max(MaxAdverse, adverse);
    }

    public void CountBar() => BarsHeld++;

    /// <summary>Stop móvel: só aperta, nunca afrouxa.</summary>
    /// <param name="protectionVersion">Regra que pediu o aperto, gravada para o extrato explicar o stop.</param>
    public bool TightenStop(decimal candidate, string? protectionVersion = null)
    {
        var tighter = Stop is null
            || (Direction == PositionDirection.Long && candidate > Stop)
            || (Direction == PositionDirection.Short && candidate < Stop);
        if (tighter)
        {
            Stop = candidate;
            if (protectionVersion is not null)
            {
                ProtectionVersion = protectionVersion;
            }
        }

        return tighter;
    }

    /// <summary>
    /// Adota como verdadeiro o stop que está na corretora, quando ele é MAIS protetivo que o registrado.
    ///
    /// <para>Existe separado de <see cref="TightenStop"/> porque não é o robô apertando a proteção: é o livro
    /// se corrigindo. Sem isso, a catraca aprovaria como "melhora" um stop que na corretora é pior, e a
    /// invariante valeria na nossa contabilidade, não onde o dinheiro está.</para>
    /// </summary>
    public void AdoptBrokerStop(decimal stop)
    {
        Stop = stop;
        if (RiskPerUnit <= 0)
        {
            RiskPerUnit = Math.Abs(EntryPrice - stop);
        }
    }

    public bool IsTargetHit(decimal bid, decimal ask) =>
        TargetPrice is { } target && (Direction == PositionDirection.Long ? bid > 0 && bid >= target : ask > 0 && ask <= target);

    public bool IsStopHit(decimal bid, decimal ask) =>
        Stop is { } stop && (Direction == PositionDirection.Long ? bid > 0 && bid <= stop : ask > 0 && ask >= stop);

    public FeatureVector? FeatureVector => Features.Count == Learning.FeatureVector.Count ? new FeatureVector(Features) : null;
}

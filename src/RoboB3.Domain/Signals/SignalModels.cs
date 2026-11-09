using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace RoboB3.Domain.Signals;

/// <summary>Direção anunciada por quem publicou o sinal.</summary>
public enum SignalDirection
{
    Buy = 1,
    Sell = 2,
}

/// <summary>
/// Em que terreno o resultado foi obtido. Resultado simulado nunca pode ser somado a resultado de
/// conta demo ou real: o primeiro é uma reconstrução nossa, os outros dois aconteceram.
/// </summary>
public enum ResultBasis
{
    /// <summary>Reconstruído no histórico pelo <see cref="SignalVerifier"/>.</summary>
    Simulated = 1,

    /// <summary>Executado na conta demo.</summary>
    Demo = 2,

    /// <summary>Executado na conta real.</summary>
    Real = 3,
}

/// <summary>Mensagem como chegou, antes de qualquer interpretação.</summary>
public sealed record SignalMessage(string ProviderKey, DateTimeOffset PublishedAt, string Text, string? ExternalId = null);

/// <summary>
/// Sinal estruturado a partir de uma mensagem. Só existe quando ativo, direção, entrada, stop e ao
/// menos um alvo foram lidos e são coerentes entre si: sem isso não há sinal, e não há operação.
/// </summary>
public sealed record ParsedSignal(
    string ProviderKey,
    DateTimeOffset PublishedAt,
    string Symbol,
    SignalDirection Direction,
    decimal Entry,
    decimal Stop,
    IReadOnlyList<decimal> Targets)
{
    /// <summary>Distância da entrada até o stop, em preço. É o risco planejado por unidade.</summary>
    public decimal RiskPerUnit => Math.Abs(Entry - Stop);

    /// <summary>Primeiro alvo: é o que o verificador usa para sair, por ser o único sempre presente.</summary>
    public decimal FirstTarget => Targets[0];

    /// <summary>Quantas vezes o risco o primeiro alvo paga, se tudo correr como anunciado.</summary>
    public decimal RewardToRisk => RiskPerUnit == 0 ? 0 : Math.Round(Math.Abs(FirstTarget - Entry) / RiskPerUnit, 2);

    /// <summary>
    /// Identidade do sinal pelo seu conteúdo, para reconhecer republicação e reenvio. Não entra o
    /// horário: o mesmo sinal repetido dez minutos depois é o mesmo sinal, não um novo.
    /// </summary>
    public string Fingerprint
    {
        get
        {
            var alvos = string.Join("/", Targets.Select(t => t.ToString(CultureInfo.InvariantCulture)));
            var texto = string.Create(CultureInfo.InvariantCulture,
                $"{ProviderKey}|{Symbol}|{Direction}|{Entry}|{Stop}|{alvos}");
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(texto)))[..16];
        }
    }
}

/// <summary>
/// Por que uma mensagem não virou sinal. Guardado em vez de descartado: a proporção de mensagens
/// ilegíveis de uma fonte diz tanto sobre ela quanto o resultado das que deram para ler.
/// </summary>
public sealed record SignalRejection(string Reason, string? Field = null);

/// <summary>Resultado da leitura: ou um sinal, ou o motivo de não haver sinal. Nunca os dois.</summary>
public sealed record SignalParseResult
{
    private SignalParseResult(ParsedSignal? signal, SignalRejection? rejection)
    {
        Signal = signal;
        Rejection = rejection;
    }

    public ParsedSignal? Signal { get; }

    public SignalRejection? Rejection { get; }

    public bool Accepted => Signal is not null;

    public static SignalParseResult Accept(ParsedSignal signal) =>
        new(signal ?? throw new ArgumentNullException(nameof(signal)), null);

    public static SignalParseResult Reject(string reason, string? field = null) =>
        new(null, new SignalRejection(reason, field));
}

/// <summary>Como o sinal terminou quando reconstruído no histórico.</summary>
public enum SignalResultKind
{
    /// <summary>O preço nunca chegou à entrada dentro do prazo: não houve operação.</summary>
    NotTriggered = 1,

    /// <summary>Saiu no primeiro alvo.</summary>
    Target = 2,

    /// <summary>Saiu no stop.</summary>
    Stop = 3,

    /// <summary>Entrou e o prazo acabou com a posição aberta; avaliada a preço de mercado.</summary>
    OpenAtDeadline = 4,
}

/// <summary>
/// O que aconteceu com um sinal, reconstruído barra a barra no histórico. Os preços de execução já
/// incluem slippage e os custos de entrada e saída estão em <see cref="Costs"/>.
/// </summary>
public sealed record SignalOutcome(
    ParsedSignal Signal,
    SignalResultKind Kind,
    ResultBasis Basis,
    int Quantity,
    DateTimeOffset? EntryTime,
    decimal? EntryFill,
    DateTimeOffset? ExitTime,
    decimal? ExitFill,
    decimal GrossProfit,
    decimal Costs,
    decimal NetProfit,
    decimal RMultiple,
    int BarsHeld,
    bool AmbiguousBar)
{
    /// <summary>Entrou de fato, independente de ter dado certo.</summary>
    public bool Executed => Kind is not SignalResultKind.NotTriggered;

    /// <summary>Ganhou dinheiro depois dos custos.</summary>
    public bool Won => Executed && NetProfit > 0;
}

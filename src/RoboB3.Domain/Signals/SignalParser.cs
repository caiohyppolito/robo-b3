using System.Globalization;
using System.Text.RegularExpressions;
using RoboB3.Domain.Backtesting;

namespace RoboB3.Domain.Signals;

/// <summary>
/// Lê uma mensagem de sinal em português e devolve um sinal estruturado, ou o motivo de não haver
/// sinal. Nunca completa o que falta: mensagem sem stop, sem alvo ou incoerente é recusada, porque
/// um sinal pela metade viraria uma posição sem proteção.
/// </summary>
public static partial class SignalParser
{
    /// <summary>Palavras de quatro letras seguidas de número que não são código de ação.</summary>
    private static readonly HashSet<string> NotTickers = new(StringComparer.OrdinalIgnoreCase)
    {
        "ALVO", "STOP", "GAIN", "LOSS", "PARC", "ENTR", "SAIR", "META", "RISC", "LOTE", "ZONA", "NIVE",
    };

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    [GeneratedRegex(@"\b(WIN|WDO|IND|DOL)(?:FUT|\$N?|[FGHJKMNQUVXZ]\d{2})?(?![A-Z])", RegexOptions.IgnoreCase)]
    private static partial Regex FuturesSymbol();

    [GeneratedRegex(@"\b([A-Za-z]{4})(\d{1,2})\b")]
    private static partial Regex StockSymbol();

    [GeneratedRegex(@"\b(COMPRA|COMPRAR|BUY|LONG)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BuyWord();

    [GeneratedRegex(@"\b(VENDA|VENDER|SELL|SHORT)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SellWord();

    [GeneratedRegex(@"\b(?:ENTRADA|ENTRY|ENTRAR|COMPRA\s+EM|VENDA\s+EM)\s*(?:EM\s*)?[:=]?\s*(\d[\d.,]*)", RegexOptions.IgnoreCase)]
    private static partial Regex EntryField();

    [GeneratedRegex(@"\b(?:STOP(?!\s*GAIN)(?:\s*LOSS)?|SL)\s*[:=]?\s*(\d[\d.,]*)", RegexOptions.IgnoreCase)]
    private static partial Regex StopField();

    [GeneratedRegex(@"\b(?:ALVOS?|TARGETS?|TAKE\s*PROFIT|TP|GAIN|PARCIAL)\s*\d*\s*[:=]?\s*(\d[\d.,]*)", RegexOptions.IgnoreCase)]
    private static partial Regex TargetField();

    /// <summary>Lê a mensagem. O texto é dado não confiável: nada dele vira comando, só número e código.</summary>
    public static SignalParseResult Parse(SignalMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (string.IsNullOrWhiteSpace(message.Text))
        {
            return SignalParseResult.Reject("mensagem vazia");
        }

        var text = message.Text;
        if (TryReadSymbol(text) is not { } symbol)
        {
            return SignalParseResult.Reject("não achei o ativo na mensagem", "ativo");
        }

        if (TryReadDirection(text) is not { } direction)
        {
            return SignalParseResult.Reject("não achei compra nem venda na mensagem", "direção");
        }

        var tick = InstrumentSpec.TickSizeFor(symbol);

        if (ReadOne(EntryField(), text, tick) is not { } entry)
        {
            return SignalParseResult.Reject("não achei o preço de entrada, ou ele está ambíguo", "entrada");
        }

        if (ReadOne(StopField(), text, tick) is not { } stop)
        {
            return SignalParseResult.Reject("não achei o stop, ou ele está ambíguo", "stop");
        }

        var targets = ReadMany(TargetField(), text, tick);
        if (targets.Count == 0)
        {
            return SignalParseResult.Reject("não achei nenhum alvo, ou todos estão ambíguos", "alvo");
        }

        // Coerência: o stop tem de ficar do lado da perda e o alvo do lado do ganho. Mensagem em que
        // isso não vale está trocada ou truncada, e seguir em frente inverteria a proteção.
        var ok = direction == SignalDirection.Buy
            ? stop < entry && targets[0] > entry
            : stop > entry && targets[0] < entry;
        if (!ok)
        {
            return SignalParseResult.Reject(
                string.Format(PtBr, "para {0}, stop {1:0.#####} e alvo {2:0.#####} não cercam a entrada {3:0.#####}",
                    direction == SignalDirection.Buy ? "compra" : "venda", stop, targets[0], entry),
                "coerência");
        }

        return SignalParseResult.Accept(
            new ParsedSignal(message.ProviderKey, message.PublishedAt, symbol, direction, entry, stop, targets));
    }

    private static string? TryReadSymbol(string text)
    {
        var future = FuturesSymbol().Match(text);
        if (future.Success)
        {
            // O contrato vira a raiz: o histórico contínuo é gravado por raiz, não por vencimento.
            return future.Groups[1].Value.ToUpperInvariant();
        }

        foreach (var match in StockSymbol().Matches(text).Cast<Match>())
        {
            var letters = match.Groups[1].Value;
            if (!NotTickers.Contains(letters))
            {
                return (letters + match.Groups[2].Value).ToUpperInvariant();
            }
        }

        return null;
    }

    private static SignalDirection? TryReadDirection(string text)
    {
        var buy = BuyWord().Match(text);
        var sell = SellWord().Match(text);
        if (buy.Success && sell.Success)
        {
            // As duas palavras aparecem ("compra ... alvo de venda"): vale a primeira, que é o anúncio.
            return buy.Index <= sell.Index ? SignalDirection.Buy : SignalDirection.Sell;
        }

        if (buy.Success)
        {
            return SignalDirection.Buy;
        }

        return sell.Success ? SignalDirection.Sell : null;
    }

    private static decimal? ReadOne(Regex field, string text, decimal tick)
    {
        var match = field.Match(text);
        return match.Success && TryParsePrice(match.Groups[1].Value, tick, out var value) ? value : null;
    }

    private static List<decimal> ReadMany(Regex field, string text, decimal tick)
    {
        var values = new List<decimal>();
        foreach (var match in field.Matches(text).Cast<Match>())
        {
            if (TryParsePrice(match.Groups[1].Value, tick, out var value) && !values.Contains(value))
            {
                values.Add(value);
            }
        }

        return values;
    }

    /// <summary>
    /// Lê um preço escrito à brasileira. O caso difícil é um ponto só com três casas depois:
    /// "158.500" no mini índice são 158.500 pontos, mas "40.500" numa ação poderia ser R$ 40,50 ou
    /// R$ 40.500. Quem decide é o tick do ativo — o mini índice anda de 5 em 5 pontos, então 158,5
    /// não existe. Quando as duas leituras caem no tick, o preço é ambíguo de verdade e a mensagem
    /// é recusada em vez de adivinhada.
    /// </summary>
    public static bool TryParsePrice(string raw, decimal tick, out decimal price)
    {
        price = 0m;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var text = raw.Trim().TrimEnd('.', ',');
        if (text.Contains(',', StringComparison.Ordinal))
        {
            // Vírgula presente: ela é a decimal e o ponto é separador de milhar. Sem ambiguidade.
            return Positive(text.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.'), out price);
        }

        var dots = text.Count(c => c == '.');
        if (dots == 0)
        {
            return Positive(text, out price);
        }

        if (dots > 1)
        {
            return Positive(text.Replace(".", string.Empty, StringComparison.Ordinal), out price);
        }

        var trailing = text.Length - text.IndexOf('.', StringComparison.Ordinal) - 1;
        if (trailing != 3)
        {
            return Positive(text, out price);
        }

        if (!Positive(text, out var asDecimal) ||
            !Positive(text.Replace(".", string.Empty, StringComparison.Ordinal), out var asThousands))
        {
            return false;
        }

        var decimalFits = OnTick(asDecimal, tick);
        if (decimalFits == OnTick(asThousands, tick))
        {
            return false;
        }

        price = decimalFits ? asDecimal : asThousands;
        return true;
    }

    private static bool OnTick(decimal value, decimal tick) => tick <= 0m || value % tick == 0m;

    private static bool Positive(string text, out decimal value) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out value) && value > 0m;
}

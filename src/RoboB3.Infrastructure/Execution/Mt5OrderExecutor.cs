using System.Globalization;
using System.Text;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using RoboB3.Application.Abstractions;
using RoboB3.Domain.Execution;
using RoboB3.Domain.Trading;

namespace RoboB3.Infrastructure.Execution;

/// <summary>
/// Envia ordens ao MetaTrader 5 pelo conector local. Sem novas tentativas automáticas: repetir uma ordem pode duplicá-la.
/// Se a resposta não chegar, a ordem é tratada como não confirmada e a conciliação do próximo ciclo decide (e trava, se preciso).
/// </summary>
internal sealed class Mt5OrderExecutor(HttpClient http, ExecutionMode mode) : IOrderExecutor
{
    /// <summary>Número mágico das ordens do robô no MT5 (o mesmo do conector).</summary>
    public const long RobotMagic = 20261107;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public ExecutionMode Mode => mode;

    public async Task<OrderResult> SendAsync(OrderInstruction instruction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        var body = new OrderDto(
            instruction.Symbol,
            instruction.Side == OrderSide.Buy ? "buy" : "sell",
            instruction.Quantity,
            instruction.StopLoss,
            instruction.PositionTicket,
            instruction.ClientOrderId,
            mode == ExecutionMode.Mt5Real ? "real" : "demo",
            Mt5Comment(instruction.Reason),
            instruction.TakeProfit);

        try
        {
            using var response = await http.PostAsJsonAsync("orders", body, Json, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadDetailAsync(response, cancellationToken);
                return new OrderResult(false, 0, 0, null, $"Conector recusou a ordem: {error}");
            }

            var result = await response.Content.ReadFromJsonAsync<OrderResultDto>(Json, cancellationToken)
                ?? throw new JsonException("Resposta vazia.");
            return new OrderResult(result.Filled, result.Price ?? 0, result.Volume ?? 0, result.Ticket, result.Message ?? string.Empty, result.StopConfirmed);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new OrderResult(false, 0, 0, null, $"Sem confirmação do conector ({ex.Message}). Confira a posição no MT5.");
        }
    }

    public async Task<bool> UpdateStopAsync(string symbol, long ticket, decimal stop, CancellationToken cancellationToken)
    {
        try
        {
            var url = string.Create(CultureInfo.InvariantCulture, $"positions/{ticket}/stop?symbol={Uri.EscapeDataString(symbol)}&stop_loss={stop}");
            using var response = await http.PostAsync(url, null, cancellationToken);
            return response.IsSuccessStatusCode
                && (await response.Content.ReadFromJsonAsync<StopResultDto>(Json, cancellationToken))?.Ok == true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<BrokerPosition>?> GetPositionsAsync(CancellationToken cancellationToken)
    {
        var positions = await http.GetFromJsonAsync<List<PositionDto>>("positions", Json, cancellationToken)
            ?? throw new InvalidOperationException("Conector não informou as posições.");
        return positions
            .Select(p => new BrokerPosition(p.Ticket, p.Symbol, p.Side == "buy" ? OrderSide.Buy : OrderSide.Sell, p.Volume, p.Price, p.StopLoss, p.Magic == RobotMagic))
            .ToList();
    }

    public async Task<decimal?> GetClosingPriceAsync(long ticket, CancellationToken cancellationToken) =>
        (await http.GetFromJsonAsync<ClosingPriceDto>($"positions/{ticket}/closing-price", Json, cancellationToken))?.Price;

    public async Task<decimal?> GetEquityAsync(CancellationToken cancellationToken) =>
        (await http.GetFromJsonAsync<AccountDto>("account", Json, cancellationToken))?.Equity;

    public async Task<decimal?> GetFreeMarginAsync(CancellationToken cancellationToken) =>
        (await http.GetFromJsonAsync<AccountDto>("account", Json, cancellationToken))?.MarginFree;

    private static async Task<string> ReadDetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<DetailDto>(Json, cancellationToken);
            return problem?.Detail?.ToString() ?? $"HTTP {(int)response.StatusCode}";
        }
        catch (JsonException)
        {
            return $"HTTP {(int)response.StatusCode}";
        }
    }

    /// <summary>
    /// Comentário que o MT5 aceita: ASCII e no máximo 29 caracteres.
    ///
    /// <para>Limite <b>medido</b> contra o terminal da Clear em 16/11/2026, não suposto: com 30 ou 31
    /// caracteres o <c>order_send</c> nem chega ao servidor — a biblioteca devolve
    /// <c>(-2, 'Invalid "comment" argument')</c> e a ordem não sai. O robô mandava 31 (o prefixo
    /// <c>robo-b3 </c> mais a razão, cortados em 31) e perdeu o primeiro sinal ao vivo por isso.</para>
    ///
    /// <para>O prefixo saiu porque não identificava nada: quem diz que a ordem é do robô é o magic
    /// <see cref="RobotMagic"/>, e os 8 caracteres gastos no prefixo tiravam a parte informativa da
    /// razão. Acento também sai, porque o campo é de bytes e as razões de saída têm acento
    /// ("saída pela estratégia"). O conector saneia de novo na fronteira, para nenhum chamador
    /// derrubar uma ordem por causa de um campo cosmético.</para>
    /// </summary>
    internal static string Mt5Comment(string reason)
    {
        var ascii = new string(reason.Normalize(NormalizationForm.FormD)
            .Where(c => c < 128 && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .ToArray());
        // Apara a sobra: cortar em 29 costuma cair no meio de um espaço.
        return (ascii.Length <= 29 ? ascii : ascii[..29]).TrimEnd();
    }

    internal sealed record OrderDto(
        string Symbol,
        string Side,
        int Volume,
        [property: JsonPropertyName("stop_loss")] decimal? StopLoss,
        [property: JsonPropertyName("position_ticket")] long? PositionTicket,
        [property: JsonPropertyName("client_id")] string ClientId,
        [property: JsonPropertyName("expected_mode")] string ExpectedMode,
        string Comment,
        [property: JsonPropertyName("take_profit")] decimal? TakeProfit = null);

    internal sealed record OrderResultDto(bool Filled, decimal? Price, int? Volume, long? Ticket, string? Message,
        [property: JsonPropertyName("stop_confirmed")] bool? StopConfirmed = null);

    internal sealed record StopResultDto(bool Ok, string? Message);

    internal sealed record PositionDto(long Ticket, string Symbol, string Side, int Volume, decimal Price, decimal? StopLoss, long Magic);

    internal sealed record ClosingPriceDto(long Ticket, decimal? Price);

    internal sealed record AccountDto(decimal Equity, bool IsDemo, decimal MarginFree);

    internal sealed record DetailDto(JsonElement? Detail);
}

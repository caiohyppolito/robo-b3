using RoboB3.Domain.Common;

namespace RoboB3.Domain.Strategies;

public static class StrategyKeys
{
    public const string BuyAndHold = "buy-and-hold";
    public const string SmaCross = "sma-cross";
    public const string DonchianBreakout = "donchian-breakout";
    public const string RsiMeanReversion = "rsi-mean-reversion";
    public const string EmaVwap = "ema-vwap";
    public const string LevelBreakout = "level-breakout";
    public const string LevelBounce = "level-bounce";
    public const string Dunnigan = "dunnigan-pullback";
    public const string RegimePullback = "regime-pullback";
    public const string LevelRetest = "level-retest";
    public const string LevelBounceSideways = "level-bounce-lateral";
}

public sealed record StrategyDefinition(
    string Key,
    string Name,
    string Description,
    IReadOnlyList<ParameterDefinition> Parameters,
    Func<StrategyParameters, IStrategy> Factory)
{
    public StrategyParameters DefaultParameters() =>
        new(Parameters.ToDictionary(p => p.Name, p => p.Default));

    /// <summary>Valida os parâmetros e completa os ausentes com o padrão.</summary>
    public StrategyParameters Normalize(IReadOnlyDictionary<string, decimal>? values)
    {
        var result = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in Parameters)
        {
            var value = values is not null && values.TryGetValue(parameter.Name, out var v) ? v : parameter.Default;
            if (value < parameter.Min || value > parameter.Max)
            {
                throw new DomainException($"Parâmetro '{parameter.Name}' deve estar entre {parameter.Min} e {parameter.Max}.");
            }

            result[parameter.Name] = value;
        }

        if (values is not null)
        {
            var unknown = values.Keys.Where(k => !result.ContainsKey(k)).ToList();
            if (unknown.Count > 0)
            {
                throw new DomainException($"Parâmetros desconhecidos para {Key}: {string.Join(", ", unknown)}.");
            }
        }

        return new StrategyParameters(result);
    }

    public IStrategy Create(StrategyParameters parameters) => Factory(parameters);

    /// <summary>Todas as combinações da grade de otimização.</summary>
    public IEnumerable<StrategyParameters> Grid()
    {
        IEnumerable<Dictionary<string, decimal>> combos = [new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)];
        foreach (var parameter in Parameters)
        {
            combos = combos.SelectMany(c => parameter.Grid.Select(value => new Dictionary<string, decimal>(c, StringComparer.OrdinalIgnoreCase) { [parameter.Name] = value }));
        }

        return combos.Select(c => new StrategyParameters(c));
    }
}

/// <summary>Catálogo das estratégias disponíveis, com parâmetros padrão e grade de otimização.</summary>
public static class StrategyCatalog
{
    public static IReadOnlyList<StrategyDefinition> All { get; } =
    [
        new(
            StrategyKeys.BuyAndHold,
            "Comprar e segurar",
            "Referência: compra no início e segura até o fim. Toda estratégia precisa vencer esta.",
            [],
            _ => new BuyAndHoldStrategy()),
        new(
            StrategyKeys.SmaCross,
            "Cruzamento de médias",
            "Tendência: comprado com a média rápida acima da lenta. Stop em ATRs.",
            [
                new("fast", "Média rápida (dias)", 20, 2, 100, [10, 20, 50]),
                new("slow", "Média lenta (dias)", 100, 10, 300, [100, 200]),
                new("atrStop", "Stop (múltiplos de ATR)", 3, 0.5m, 10, [2, 3]),
                new("adxMin", "ADX mínimo para entrar (0 = sem filtro)", 0, 0, 60, [0, 25]),
            ],
            p => new SmaCrossStrategy(p.GetInt("fast"), p.GetInt("slow"), p.Get("atrStop"), p.Get("adxMin"))),
        new(
            StrategyKeys.DonchianBreakout,
            "Rompimento de canal",
            "Momentum: entra no rompimento da máxima/mínima de N dias, sai no rompimento de um canal mais curto.",
            [
                new("entry", "Canal de entrada (dias)", 55, 5, 250, [20, 55]),
                new("exit", "Canal de saída (dias)", 20, 2, 100, [10, 20]),
                new("atrStop", "Stop (múltiplos de ATR)", 2, 0.5m, 10, [2, 3]),
                new("adxMin", "ADX mínimo para entrar (0 = sem filtro)", 0, 0, 60, [0, 25]),
            ],
            p => new DonchianBreakoutStrategy(p.GetInt("entry"), p.GetInt("exit"), p.Get("atrStop"), p.Get("adxMin"))),
        new(
            StrategyKeys.RsiMeanReversion,
            "Reversão à média (RSI)",
            "Compra quedas fortes dentro de tendência de alta e sai no repique.",
            [
                new("rsiPeriod", "Período do RSI (dias)", 2, 2, 30, [2, 3]),
                new("entryLevel", "RSI de entrada (abaixo de)", 10, 1, 50, [5, 10, 20]),
                new("trend", "Média de tendência (dias)", 200, 20, 300, [100, 200]),
                new("maxBars", "Máximo de dias na posição", 10, 1, 60, [10]),
            ],
            p => new RsiMeanReversionStrategy(p.GetInt("rsiPeriod"), p.Get("entryLevel"), p.GetInt("trend"), p.GetInt("maxBars"))),
        new(
            StrategyKeys.EmaVwap,
            "EMA × SMA com VWAP (intradiário)",
            "WIN em 5 min: cruzamento da EMA rápida sobre a SMA lenta confirmado pela VWAP do dia; stop e alvo fixos em pontos. Use com day trade.",
            [
                new("fast", "EMA rápida (barras)", 9, 2, 50, [9]),
                new("slow", "SMA lenta (barras)", 21, 5, 100, [21, 34]),
                new("stopPoints", "Stop (pontos)", 100, 5, 2000, [100, 150]),
                new("targetPoints", "Alvo (pontos)", 200, 5, 5000, [200, 300]),
                new("startHhmm", "Entradas a partir de (HHMM)", 915, 900, 1800, [915]),
                new("endHhmm", "Entradas até (HHMM)", 1700, 900, 1800, [1700]),
            ],
            p => new EmaVwapStrategy(p.GetInt("fast"), p.GetInt("slow"), p.Get("stopPoints"), p.Get("targetPoints"), p.GetInt("startHhmm"), p.GetInt("endHhmm"))),
        new(
            StrategyKeys.LevelBreakout,
            "Rompimento de suporte e resistência (intradiário)",
            "Compra o rompimento da resistência do dia e vende o do suporte, a favor da VWAP. A resistência vem do intervalo de abertura, do pregão anterior ou do pivô. Use com day trade.",
            [
                new("nivel", "Referência: 0 abertura, 1 pregão anterior, 2 pivô", 0, 0, 2, [0, 1, 2]),
                new("openingMinutes", "Minutos do intervalo de abertura", 30, 5, 180, [15, 30]),
                new("stopAtr", "Stop (múltiplos de ATR)", 1.5m, 0.5m, 5, [1, 2]),
                new("targetR", "Alvo (múltiplos do stop)", 2, 0.5m, 10, [1, 2, 3]),
                new("endHhmm", "Entradas até (HHMM)", 1600, 900, 1800, [1600]),
                new("adxMin", "ADX mínimo para entrar (0 = sem filtro)", 0, 0, 60, [0, 20]),
            ],
            p => new LevelBreakoutStrategy(p.GetInt("openingMinutes"), p.Get("stopAtr"), p.Get("targetR"), p.GetInt("nivel"), p.GetInt("endHhmm"), p.Get("adxMin"))),
        new(
            StrategyKeys.LevelRetest,
            "Rompimento com reteste (intradiário)",
            "A mesma regra do rompimento, com um gatilho diferente: em vez de entrar no rompimento, espera o preço voltar a tocar o nível rompido sem perdê-lo e entra aí. Mesma grade e mesmo stop do rompimento direto, para a comparação medir o gatilho. Use com day trade.",
            [
                new("nivel", "Referência: 0 abertura, 1 pregão anterior, 2 pivô", 0, 0, 2, [0, 1, 2]),
                new("openingMinutes", "Minutos do intervalo de abertura", 30, 5, 180, [15, 30]),
                new("stopAtr", "Stop (múltiplos de ATR)", 1.5m, 0.5m, 5, [1, 2]),
                new("targetR", "Alvo (múltiplos do stop)", 2, 0.5m, 10, [1, 2, 3]),
                new("endHhmm", "Entradas até (HHMM)", 1600, 900, 1800, [1600]),
                new("adxMin", "ADX mínimo para entrar (0 = sem filtro)", 0, 0, 60, [0, 20]),
                new("retestBars", "Barras para o reteste acontecer", 6, 2, 20, [6]),
            ],
            p => new LevelBreakoutStrategy(
                p.GetInt("openingMinutes"),
                p.Get("stopAtr"),
                p.Get("targetR"),
                p.GetInt("nivel"),
                p.GetInt("endHhmm"),
                p.Get("adxMin"),
                p.GetInt("retestBars"))),
        new(
            StrategyKeys.LevelBounce,
            "Toque no suporte e na resistência (intradiário)",
            "Compra ao chegar no suporte e vende ao chegar na resistência, com alvo e stop em percentual. Use com day trade.",
            [
                new("nivel", "Referência: 0 abertura, 1 pregão anterior, 2 pivô", 1, 0, 2, [0, 1, 2]),
                new("targetPercent", "Alvo (% do preço de entrada)", 0.5m, 0.05m, 20, [0.2m, 0.5m, 1m]),
                new("stopPercent", "Stop (% do preço de entrada)", 0.3m, 0.05m, 20, [0.2m, 0.3m, 0.5m]),
                new("tolerancePercent", "Distância do nível que conta como toque (%)", 0.1m, 0, 5, [0.05m, 0.1m]),
                new("openingMinutes", "Minutos do intervalo de abertura", 30, 5, 180, [30]),
                new("endHhmm", "Entradas até (HHMM)", 1600, 900, 1800, [1600]),
            ],
            p => new LevelBounceStrategy(p.GetInt("openingMinutes"), p.Get("targetPercent"), p.Get("stopPercent"), p.Get("tolerancePercent"), p.GetInt("nivel"), p.GetInt("endHhmm"))),
        new(
            StrategyKeys.LevelBounceSideways,
            "Toque no suporte e na resistência, só no regime lateral (intradiário)",
            "O mesmo toque no nível, restrito aos momentos em que o M15 não tem direção — que é onde um nível tem razão para segurar. Mesma grade do original, para a comparação medir o filtro de regime. Use com day trade.",
            [
                new("nivel", "Referência: 0 abertura, 1 pregão anterior, 2 pivô", 1, 0, 2, [0, 1, 2]),
                new("targetPercent", "Alvo (% do preço de entrada)", 0.5m, 0.05m, 20, [0.2m, 0.5m, 1m]),
                new("stopPercent", "Stop (% do preço de entrada)", 0.3m, 0.05m, 20, [0.2m, 0.3m, 0.5m]),
                new("tolerancePercent", "Distância do nível que conta como toque (%)", 0.1m, 0, 5, [0.05m, 0.1m]),
                new("openingMinutes", "Minutos do intervalo de abertura", 30, 5, 180, [30]),
                new("endHhmm", "Entradas até (HHMM)", 1600, 900, 1800, [1600]),
            ],
            p => new LevelBounceStrategy(
                p.GetInt("openingMinutes"),
                p.Get("targetPercent"),
                p.Get("stopPercent"),
                p.Get("tolerancePercent"),
                p.GetInt("nivel"),
                p.GetInt("endHhmm"),
                sidewaysOnly: true)),
        new(
            StrategyKeys.Dunnigan,
            "Pullback de Dunnigan (stop de entrada)",
            "Na tendência, espera uma correção de barras com máximas e mínimas menores e compra com stop de entrada acima da última máxima, só se o preço retomar. Stop abaixo da correção e alvo em múltiplos do risco.",
            [
                new("setupBars", "Barras da correção", 3, 2, 6, [3, 4]),
                new("trendPeriod", "Média da tendência (barras)", 50, 10, 200, [50, 100]),
                new("offsetAtr", "Folga do stop de entrada (× ATR)", 0.1m, 0, 1, [0.1m]),
                new("targetR", "Alvo (múltiplos do risco)", 2, 0.5m, 5, [1.5m, 2]),
            ],
            p => new DunniganPullbackStrategy(p.GetInt("setupBars"), p.GetInt("trendPeriod"), p.Get("offsetAtr"), p.Get("targetR"))),
        new(
            StrategyKeys.RegimePullback,
            "Correção com regime do tempo maior (três tempos)",
            "Três tempos gráficos: o M15 diz se o mercado está de alta, de baixa ou de lado; o M5 forma a correção; o stop de entrada dispara na retomada. É o pullback de Dunnigan com a tendência trocada pelo regime do tempo maior — a comparação entre as duas mede a hipótese, não duas implementações. Use com day trade.",
            [
                new("setupBars", "Barras da correção", 2, 2, 6, [2, 3]),
                new("emaPeriod", "EMA do regime no M15 (intervalos)", 21, 5, 100, [13, 21]),
                new("adxMin", "ADX mínimo no M15 (0 = sem filtro de lateral)", 20, 0, 60, [0, 20]),
                new("offsetAtr", "Folga do stop de entrada (× ATR)", 0.1m, 0, 1, [0.1m]),
                new("targetR", "Alvo (múltiplos do risco)", 2, 0.5m, 5, [1.5m, 2]),
                new("endHhmm", "Entradas até (HHMM)", 1600, 900, 1800, [1600]),
            ],
            p => new RegimePullbackStrategy(
                p.GetInt("setupBars"),
                p.GetInt("emaPeriod"),
                p.Get("adxMin"),
                p.Get("offsetAtr"),
                p.Get("targetR"),
                p.GetInt("endHhmm"))),
    ];

    public static StrategyDefinition Get(string key) =>
        All.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase))
        ?? throw new DomainException($"Estratégia '{key}' não existe.");
}

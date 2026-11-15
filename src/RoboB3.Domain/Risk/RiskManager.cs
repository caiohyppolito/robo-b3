using RoboB3.Domain.MarketData;
using RoboB3.Domain.Trading;

namespace RoboB3.Domain.Risk;

/// <summary>
/// Regras de risco puras (sem I/O). Toda ordem passa por aqui antes de ir para a corretora.
/// </summary>
public static class RiskManager
{
    /// <summary>Retorna o motivo para travar o robô, ou nulo se os limites globais estão respeitados.</summary>
    public static string? FindGlobalBreach(PortfolioSnapshot portfolio, RiskLimits limits)
    {
        ArgumentNullException.ThrowIfNull(portfolio);
        ArgumentNullException.ThrowIfNull(limits);

        if (portfolio.DailyLossPercent >= limits.MaxDailyLossPercent)
        {
            return $"Perda diária de {portfolio.DailyLossPercent:F2}% atingiu o limite de {limits.MaxDailyLossPercent:F2}%.";
        }

        if (portfolio.DrawdownPercent >= limits.MaxDrawdownPercent)
        {
            return $"Drawdown de {portfolio.DrawdownPercent:F2}% atingiu o limite de {limits.MaxDrawdownPercent:F2}%.";
        }

        return null;
    }

    public static RiskDecision Evaluate(
        OrderRequest order,
        PortfolioSnapshot portfolio,
        RiskLimits limits,
        TradingState state)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(portfolio);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(state);

        var violations = new List<string>();
        var current = portfolio.FindPosition(order.Symbol);
        var currentQuantity = current?.Quantity ?? 0;
        var resultingQuantity = currentQuantity + order.SignedQuantity;
        var reducesRisk = Math.Abs(resultingQuantity) < Math.Abs(currentQuantity)
            && Math.Sign(resultingQuantity) != -Math.Sign(currentQuantity);

        // Ordens que só reduzem posição são sempre permitidas: zerar nunca pode ser bloqueado.
        if (reducesRisk)
        {
            return RiskDecision.Approved;
        }

        if (state.IsHalted)
        {
            violations.Add($"Robô travado: {state.HaltReason}");
        }

        var breach = FindGlobalBreach(portfolio, limits);
        if (breach is not null)
        {
            violations.Add(breach);
        }

        if (current is null && portfolio.Positions.Count >= limits.MaxOpenPositions)
        {
            violations.Add($"Limite de {limits.MaxOpenPositions} posições abertas atingido.");
        }

        if (order.AssetClass == AssetClass.Future)
        {
            var otherContracts = portfolio.Positions
                .Where(p => p.AssetClass == AssetClass.Future && p != current)
                .Sum(p => Math.Abs(p.Quantity));
            var totalContracts = otherContracts + Math.Abs(resultingQuantity);
            if (totalContracts > limits.MaxFuturesContracts)
            {
                violations.Add($"Total de {totalContracts} contratos futuros excede o limite de {limits.MaxFuturesContracts}.");
            }
        }
        else
        {
            var exposure = Math.Abs(resultingQuantity) * order.Price;
            var maxExposure = portfolio.Equity * limits.MaxPositionPercentPerAsset / 100m;
            if (exposure > maxExposure)
            {
                violations.Add(
                    $"Exposição de {exposure:N2} em {order.Symbol} excede {limits.MaxPositionPercentPerAsset:F2}% do patrimônio ({maxExposure:N2}).");
            }
        }

        violations.AddRange(FindAggregateRiskBreaches(order, portfolio, limits));

        return violations.Count == 0 ? RiskDecision.Approved : new RiskDecision(violations);
    }

    /// <summary>
    /// O teto do risco em jogo ao mesmo tempo, e o sub-teto por ativo e direção.
    ///
    /// <para>É este o controle que importa quando as estratégias se acumulam: três compras de WIN não são
    /// três riscos independentes, são a mesma aposta três vezes, e um único movimento contrário acerta
    /// todas. O risco contado é o ATUAL (distância do preço até o stop de cada posição), não o inicial:
    /// posição com o stop já acima da entrada não ocupa orçamento nenhum.</para>
    ///
    /// <para>Quando uma posição que NASCEU com stop aparece sem ele, o risco em jogo deixou de ser medível e
    /// entradas novas são bloqueadas até haver stop: risco que era medido e deixou de ser não vale zero.
    /// Posição que nunca teve stop (uma estratégia de comprar e segurar, por exemplo) é outro caso — ela não
    /// ocupa este orçamento, que é de risco até o stop, e quem a contém são os limites de exposição por ativo,
    /// de contratos futuros, de perda diária e de drawdown. É uma limitação declarada deste teto.</para>
    /// </summary>
    private static IEnumerable<string> FindAggregateRiskBreaches(OrderRequest order, PortfolioSnapshot portfolio, RiskLimits limits)
    {
        if (limits.MaxAggregateRiskPercent >= 100m)
        {
            yield break;
        }

        var ceiling = portfolio.Equity * limits.MaxAggregateRiskPercent / 100m;
        var unmeasured = portfolio.Positions.Where(p => p.OpenRisk is null).Select(p => p.Symbol).ToList();
        if (unmeasured.Count > 0)
        {
            yield return $"Risco em jogo não pôde ser medido inteiro: {string.Join(", ", unmeasured)} abriu com stop e está sem. " +
                "Entradas novas ficam bloqueadas enquanto existir posição desprotegida.";
            yield break;
        }

        // Entrada sem stop não entra nesta conta: o orçamento é de risco até o stop. Ela é limitada pela
        // exposição por ativo, pelo teto de contratos e pelos limites de perda diária e drawdown.
        var incoming = order.RiskAtStop ?? 0m;
        var aggregate = portfolio.Positions.Sum(p => p.OpenRisk!.Value);
        if (aggregate + incoming > ceiling)
        {
            yield return $"Risco em jogo de {aggregate:N2} mais {incoming:N2} desta ordem passaria do teto de " +
                $"{ceiling:N2} ({limits.MaxAggregateRiskPercent:F2}% do patrimônio).";
        }

        if (limits.MaxCorrelatedRiskPercent >= 100m)
        {
            yield break;
        }

        var sameSide = Math.Sign(order.SignedQuantity);
        var correlated = portfolio.Positions
            .Where(p => string.Equals(p.Symbol, order.Symbol, StringComparison.OrdinalIgnoreCase) && Math.Sign(p.Quantity) == sameSide)
            .Sum(p => p.OpenRisk!.Value);
        var correlatedCeiling = ceiling * limits.MaxCorrelatedRiskPercent / 100m;
        if (correlated + incoming > correlatedCeiling)
        {
            yield return $"{order.Symbol} {(sameSide > 0 ? "comprado" : "vendido")} já concentra {correlated:N2} de risco; " +
                $"com {incoming:N2} passaria do sub-teto de {correlatedCeiling:N2} para um mesmo ativo e direção.";
        }
    }
}

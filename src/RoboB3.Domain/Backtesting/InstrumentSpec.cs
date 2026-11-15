using RoboB3.Domain.MarketData;

namespace RoboB3.Domain.Backtesting;

/// <summary>Características de negociação de um ativo.</summary>
public sealed record InstrumentSpec(string Symbol, AssetClass AssetClass, int LotSize, decimal Multiplier, bool AllowShort)
{
    public bool IsFuture => AssetClass == AssetClass.Future;

    /// <summary>
    /// Variação mínima de preço: o mini índice anda de 5 em 5 pontos, o mini dólar de 0,5 e as ações de R$ 0,01.
    /// Preço fora do tick é recusado pela corretora.
    /// </summary>
    public decimal TickSize => TickSizeFor(Symbol);

    /// <summary>Aproxima o preço para o tick mais próximo, para a corretora aceitar a ordem ou o stop.</summary>
    public decimal RoundToTick(decimal price) => RoundToTick(price, TickSize);

    /// <summary>Aproxima o preço para o tick, sempre para o lado contrário a <paramref name="reference"/>.</summary>
    public decimal RoundToTickAwayFrom(decimal price, decimal reference) => RoundToTickAwayFrom(price, reference, TickSize);

    /// <summary>
    /// Quanto pior que o preço do stop a saída executa quando o mercado abre longe, em % do preço.
    ///
    /// <para>Sem isto, o dimensionamento supõe que o stop sempre executa no preço do stop — e numa
    /// noite de gap a perda passa do risco autorizado. É o p90 do gap adverso medido na nossa
    /// própria base (gap adverso para quem está comprado é <c>(fechamento anterior − abertura) /
    /// fechamento anterior</c>, contado só quando positivo):</para>
    ///
    /// <list type="table">
    /// <item><description>WIN, 801 noites, 374 gaps adversos: p50 0,21% · <b>p90 0,61%</b> · p99 1,66%</description></item>
    /// <item><description>Ações, 23.348 gaps adversos: p50 0,50% · <b>p90 1,50%</b> · p99 4,37%</description></item>
    /// <item><description>ETFs, 2.091 gaps adversos: p50 0,35% · <b>p90 1,06%</b> · p99 2,26%</description></item>
    /// </list>
    ///
    /// <para>É um p90 <b>de propósito</b>, não um pior caso: nomes individuais passam disso (MGLU3
    /// tem p90 de 2,82%) e o pior caso medido no WIN foi 14,9% em 26/10/2026. Pior caso não se
    /// dimensiona — ele é contido pelo teto de contratos, pelo limite de perda diária e por zerar a
    /// posição no fim do pregão. A reserva serve para que a noite <i>comum</i> ruim caiba no risco
    /// autorizado.</para>
    /// </summary>
    public decimal OvernightGapReservePercent => AssetClass switch
    {
        AssetClass.Future => 0.61m,
        AssetClass.Etf => 1.06m,
        _ => 1.50m,
    };

    /// <summary>
    /// Tick a partir do código do ativo, para quem só tem o símbolo em mãos (execução simulada, custos).
    /// </summary>
    public static decimal TickSizeFor(string symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        return symbol switch
        {
            var s when s.StartsWith("WIN", StringComparison.Ordinal) => 5m,
            var s when s.StartsWith("WDO", StringComparison.Ordinal) => 0.5m,
            _ => 0.01m,
        };
    }

    /// <summary>Aproxima o preço para o tick informado.</summary>
    public static decimal RoundToTick(decimal price, decimal tickSize) =>
        tickSize <= 0 ? price : Math.Round(price / tickSize, MidpointRounding.AwayFromZero) * tickSize;

    /// <summary>
    /// Aproxima o preço para o tick, escolhendo sempre o lado que AFASTA de <paramref name="reference"/>.
    ///
    /// <para>Serve para stops: arredondado para o lado de dentro, o stop ficaria mais apertado do que a
    /// fórmula pediu, e aperto que ninguém pediu é posição morrendo de ruído. Para fora, o pior caso é um
    /// tick de folga.</para>
    /// </summary>
    public static decimal RoundToTickAwayFrom(decimal price, decimal reference, decimal tickSize)
    {
        if (tickSize <= 0)
        {
            return price;
        }

        var steps = price / tickSize;
        var rounded = price < reference ? Math.Floor(steps) : Math.Ceiling(steps);
        return rounded * tickSize;
    }

    /// <summary>
    /// Mini índice: R$ 0,20 por ponto. Mini dólar: R$ 10,00 por ponto.
    /// Venda a descoberto só em futuros (em ações exigiria aluguel).
    /// </summary>
    public static InstrumentSpec For(Asset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var multiplier = asset.Symbol switch
        {
            var s when s.StartsWith("WIN", StringComparison.Ordinal) => 0.20m,
            var s when s.StartsWith("WDO", StringComparison.Ordinal) => 10m,
            _ => 1m,
        };
        return new InstrumentSpec(asset.Symbol, asset.AssetClass, asset.LotSize, multiplier, asset.IsFuture);
    }
}

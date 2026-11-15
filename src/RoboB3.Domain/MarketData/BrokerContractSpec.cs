using System.Globalization;
using RoboB3.Domain.Backtesting;

namespace RoboB3.Domain.MarketData;

/// <summary>
/// Especificação do contrato como a CORRETORA informa.
///
/// <para><see cref="StopsLevel"/> e <see cref="FreezeLevel"/> vêm em preço, já multiplicados pelo ponto.
/// Zero em qualquer campo significa "a corretora não informou" — e aí o robô não finge saber.</para>
/// </summary>
public sealed record BrokerContractSpec(
    string Symbol,
    decimal TickSize,
    decimal TickValue,
    decimal VolumeMin,
    decimal VolumeStep,
    decimal VolumeMax,
    decimal StopsLevel,
    decimal FreezeLevel,
    decimal MarginInitial)
{
    /// <summary>
    /// Quanto vale um ponto de preço em um contrato, derivado do que a corretora informa.
    /// É o mesmo número que <see cref="InstrumentSpec.Multiplier"/> guarda em tabela fixa — e é por isso
    /// que os dois podem ser comparados. Zero quando a corretora não informou tick ou valor do tick.
    /// </summary>
    public decimal Multiplier => TickSize > 0 && TickValue > 0 ? TickValue / TickSize : 0m;

    /// <summary>Distância mínima que a corretora exige entre o preço e o stop; zero quando não informada.</summary>
    public decimal MinStopDistance => Math.Max(StopsLevel, 0m);
}

/// <summary>
/// Confere a especificação que o robô supõe contra a que a corretora informa.
///
/// <para>Existe porque <see cref="InstrumentSpec"/> guarda tick e multiplicador em tabela fixa no código
/// (<c>WIN → 5 e 0,20</c>; <c>WDO → 0,5 e 10</c>) e, até 15/11/2026, ninguém conferia isso com a
/// corretora. Se a B3 mudar a especificação, ou se o símbolo resolvido não for o que se esperava, o
/// dimensionamento e o arredondamento do stop ficam errados <b>em silêncio</b> — e errado em silêncio é
/// pior que recusado com motivo. Todo projeto de referência lê esses números da corretora; este os
/// supunha.</para>
///
/// <para>Pura de propósito: a decisão de travar o robô precisa ser conferível com número na mão.</para>
/// </summary>
public static class ContractSpecCheck
{
    /// <summary>Tolerância relativa. A especificação deveria bater exata; a folga é para ruído de JSON.</summary>
    private const decimal Tolerance = 0.001m;

    /// <summary>
    /// Motivo para travar o robô, ou nulo quando a especificação confere.
    ///
    /// <para>Compara o que move dinheiro: o <b>tick</b>, que decide se a corretora aceita o preço, e o
    /// <b>multiplicador</b>, que decide o tamanho da posição. Os volumes mínimo, máximo e de incremento
    /// vêm na resposta para o extrato, mas não travam: no WIN o teto de contratos do robô é menor que
    /// qualquer um deles.</para>
    ///
    /// <para>Campo que a corretora não informou (zero) <b>não</b> trava: não se pode exigir conferência de
    /// um número que não existe. Fica dito na mensagem de quem consulta.</para>
    /// </summary>
    public static string? FindDivergence(InstrumentSpec expected, BrokerContractSpec broker)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(broker);

        if (broker.TickSize > 0 && !Matches(expected.TickSize, broker.TickSize))
        {
            return Describe(broker.Symbol, "o tick", expected.TickSize, broker.TickSize);
        }

        if (broker.Multiplier > 0 && !Matches(expected.Multiplier, broker.Multiplier))
        {
            return Describe(broker.Symbol, "o valor do ponto", expected.Multiplier, broker.Multiplier)
                + $" (tick de {Number(broker.TickSize)} valendo {Number(broker.TickValue)})";
        }

        return null;
    }

    /// <summary>A especificação chegou sem os números que o robô precisaria conferir.</summary>
    public static bool IsIncomplete(BrokerContractSpec broker)
    {
        ArgumentNullException.ThrowIfNull(broker);
        return broker.TickSize <= 0 || broker.TickValue <= 0;
    }

    private static bool Matches(decimal expected, decimal actual)
    {
        if (expected == actual)
        {
            return true;
        }

        var reference = Math.Max(Math.Abs(expected), Math.Abs(actual));
        return reference > 0 && Math.Abs(expected - actual) / reference <= Tolerance;
    }

    private static string Describe(string symbol, string what, decimal expected, decimal actual) =>
        $"Especificação divergente em {symbol}: {what} no robô é {Number(expected)} e na corretora é {Number(actual)}.";

    private static string Number(decimal value) =>
        value.ToString("0.##########", CultureInfo.GetCultureInfo("pt-BR"));
}

using RoboB3.Domain.Backtesting;
using RoboB3.Domain.Common;
using RoboB3.Domain.MarketData;

namespace RoboB3.Domain.Tests;

public class CostModelTests
{
    private static CostModel Costs(decimal slippageTicks) => new(0m, 0m, slippageTicks, 0m);

    private static InstrumentSpec Spec(string symbol, AssetClass assetClass = AssetClass.Future) =>
        new(symbol, assetClass, 1, 1m, true);

    [Fact]
    public void Slippage_de_um_tick_no_mini_indice_custa_cinco_pontos_e_nao_um_percentual_do_preco()
    {
        // Antes o slippage era 0,05% do preço: a 193.000 pontos isso dava 96,7 pontos (19 ticks) por perna,
        // quase o dobro de um stop de 100 pontos, o que inviabilizava qualquer estratégia curta em futuros.
        var tick = Spec("WINZ26").TickSize;

        var compra = Costs(1m).Fill(193_365m, isBuy: true, tick);
        var venda = Costs(1m).Fill(193_365m, isBuy: false, tick);

        Assert.Equal(193_370m, compra);
        Assert.Equal(193_360m, venda);
        Assert.Equal(5m, compra - 193_365m);
    }

    [Fact]
    public void Slippage_e_sempre_contra_quem_envia_a_ordem()
    {
        var tick = Spec("WDOZ26").TickSize;

        Assert.Equal(5_432.5m, Costs(1m).Fill(5_432m, isBuy: true, tick));
        Assert.Equal(5_431.5m, Costs(1m).Fill(5_432m, isBuy: false, tick));
    }

    [Fact]
    public void O_mesmo_numero_de_ticks_vale_valores_diferentes_em_cada_ativo()
    {
        var custos = Costs(1m);

        var miniIndice = custos.Fill(193_365m, isBuy: true, Spec("WINZ26").TickSize) - 193_365m;
        var acao = custos.Fill(45.39m, isBuy: true, Spec("PETR4", AssetClass.Stock).TickSize) - 45.39m;

        Assert.Equal(5m, miniIndice);
        Assert.Equal(0.01m, acao);
    }

    [Fact]
    public void Preco_executado_fica_sempre_no_tick_do_ativo()
    {
        // Meio tick de slippage não pode produzir preço fora do tick: a corretora não executa fora dele.
        var executado = Costs(0.5m).Fill(193_365m, isBuy: true, Spec("WINZ26").TickSize);

        Assert.Equal(0m, executado % 5m);
    }

    [Fact]
    public void Sem_slippage_o_preco_apenas_volta_para_o_tick()
    {
        Assert.Equal(193_365m, Costs(0m).Fill(193_365m, isBuy: true, Spec("WINZ26").TickSize));
        Assert.Equal(193_365m, Costs(0m).Fill(193_363m, isBuy: true, Spec("WINZ26").TickSize));
    }

    [Fact]
    public void Slippage_negativo_e_recusado() =>
        Assert.Throws<DomainException>(() => new CostModel(0m, 0m, -1m, 0m));
}

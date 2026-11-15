using RoboB3.Domain.Backtesting;
using RoboB3.Domain.MarketData;

namespace RoboB3.Domain.Tests;

/// <summary>
/// A conferência da especificação do contrato contra a corretora. Até 15/11/2026 ninguém conferia, e
/// tick e valor do ponto viviam em tabela fixa no código.
/// </summary>
public class ContractSpecCheckTests
{
    private static readonly InstrumentSpec Win = new("WIN", AssetClass.Future, 1, 0.20m, AllowShort: true);
    private static readonly InstrumentSpec Wdo = new("WDO", AssetClass.Future, 1, 10m, AllowShort: true);

    private static BrokerContractSpec Spec(decimal tickSize, decimal tickValue, string symbol = "WINZ26") =>
        new(symbol, tickSize, tickValue, VolumeMin: 1m, VolumeStep: 1m, VolumeMax: 100m,
            StopsLevel: 0m, FreezeLevel: 0m, MarginInitial: 0m);

    [Fact]
    public void Win_da_corretora_confere_com_a_tabela_do_robo()
    {
        // WIN: tick de 5 pontos valendo R$ 1,00 = R$ 0,20 por ponto, que é o multiplicador da tabela.
        Assert.Null(ContractSpecCheck.FindDivergence(Win, Spec(5m, 1m)));
    }

    [Fact]
    public void Wdo_da_corretora_confere_com_a_tabela_do_robo()
    {
        // WDO: tick de 0,5 valendo R$ 5,00 = R$ 10,00 por ponto.
        Assert.Null(ContractSpecCheck.FindDivergence(Wdo, Spec(0.5m, 5m, "WDOZ26")));
    }

    [Fact]
    public void Tick_diferente_e_divergencia()
    {
        var divergence = ContractSpecCheck.FindDivergence(Win, Spec(1m, 0.20m));

        Assert.NotNull(divergence);
        Assert.Contains("o tick", divergence, StringComparison.Ordinal);
    }

    [Fact]
    public void Valor_do_ponto_diferente_e_divergencia()
    {
        // Tick certo, valor do tick errado: o dimensionamento sairia 5x maior sem ninguém notar.
        var divergence = ContractSpecCheck.FindDivergence(Win, Spec(5m, 5m));

        Assert.NotNull(divergence);
        Assert.Contains("o valor do ponto", divergence, StringComparison.Ordinal);
    }

    [Fact]
    public void Ruido_de_arredondamento_nao_e_divergencia()
    {
        // 0,9999 de R$ 1,00: diferença de 0,01%, dentro da tolerância. Especificação não muda por ruído.
        Assert.Null(ContractSpecCheck.FindDivergence(Win, Spec(5m, 0.9999m)));
    }

    [Fact]
    public void Campo_que_a_corretora_nao_informou_nao_trava()
    {
        // Não se exige conferência de número que não existe — mas quem consulta precisa saber.
        var incomplete = Spec(0m, 0m);

        Assert.Null(ContractSpecCheck.FindDivergence(Win, incomplete));
        Assert.True(ContractSpecCheck.IsIncomplete(incomplete));
    }

    [Fact]
    public void Especificacao_completa_nao_e_incompleta()
    {
        Assert.False(ContractSpecCheck.IsIncomplete(Spec(5m, 1m)));
    }

    [Fact]
    public void Distancia_minima_do_stop_vem_do_stops_level()
    {
        var spec = Spec(5m, 1m) with { StopsLevel = 100m };

        Assert.Equal(100m, spec.MinStopDistance);
    }

    [Fact]
    public void Sem_stops_level_a_distancia_minima_e_zero()
    {
        Assert.Equal(0m, Spec(5m, 1m).MinStopDistance);
    }
}

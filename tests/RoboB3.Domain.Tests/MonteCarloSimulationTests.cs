using RoboB3.Domain.Backtesting;

namespace RoboB3.Domain.Tests;

/// <summary>
/// O sorteio das operações. O que ele responde é uma pergunta só: o resultado do backtest dependia da
/// ordem em que as operações caíram? Os testes verificam as propriedades do medidor, não um número
/// específico de caminho sorteado.
/// </summary>
public class MonteCarloSimulationTests
{
    private const decimal Capital = 100_000m;

    private static List<decimal> Repetido(decimal valor, int vezes) => [.. Enumerable.Repeat(valor, vezes)];

    [Fact]
    public void So_ganhos_nunca_produz_caminho_negativo()
    {
        var resultado = MonteCarloSimulation.Run(Repetido(500m, 40), Capital)!;

        Assert.Equal(0m, resultado.NegativePathsPercent);
        Assert.Equal(0m, resultado.WorstDrawdownPercent);

        // 40 operações de R$ 500 sobre R$ 100.000: sempre 20%, em qualquer ordem.
        Assert.Equal(20m, resultado.ReturnP5Percent);
        Assert.Equal(20m, resultado.ReturnP95Percent);
    }

    [Fact]
    public void So_perdas_nao_produz_caminho_positivo()
    {
        var resultado = MonteCarloSimulation.Run(Repetido(-500m, 40), Capital)!;

        Assert.Equal(100m, resultado.NegativePathsPercent);
        Assert.Equal(100m, resultado.RuinProbabilityPercent);
    }

    [Fact]
    public void Resultado_de_media_zero_termina_negativo_em_cerca_de_metade_dos_caminhos()
    {
        // Ganhos e perdas do mesmo tamanho em igual número: só a sequência decide, e nenhuma direção
        // deveria predominar. Se o medidor estivesse enviesado, apareceria aqui.
        var operacoes = Enumerable.Range(0, 60).Select(i => i % 2 == 0 ? 1_000m : -1_000m).ToList();

        var resultado = MonteCarloSimulation.Run(operacoes, Capital)!;

        Assert.InRange(resultado.NegativePathsPercent, 35m, 65m);
        Assert.InRange(resultado.ReturnP50Percent, -3m, 3m);
    }

    [Fact]
    public void A_ordem_das_operacoes_pode_estourar_o_limite_que_o_backtest_nao_estourou()
    {
        // Quinze perdas de R$ 1.500 e quarenta e cinco ganhos de R$ 700: o total fecha positivo, mas
        // existe ordem em que as perdas vêm juntas. É esse mergulho que o limite de risco precisa
        // aguentar, e não o do caminho único que o backtest sorteou.
        var operacoes = Enumerable.Range(0, 60).Select(i => i % 4 == 0 ? -1_500m : 700m).ToList();

        var resultado = MonteCarloSimulation.Run(operacoes, Capital, new MonteCarloRequest(Paths: 3000))!;

        Assert.True(operacoes.Sum() > 0, "a amostra tem de fechar positiva");
        Assert.True(resultado.DrawdownP95Percent > 0m, "algum caminho tem de mergulhar");
        Assert.True(resultado.WorstDrawdownPercent >= resultado.DrawdownP95Percent);
        Assert.True(resultado.DrawdownP95Percent >= resultado.DrawdownP50Percent);
    }

    [Fact]
    public void A_mesma_semente_produz_o_mesmo_relatorio()
    {
        var operacoes = Enumerable.Range(0, 50).Select(i => i % 3 == 0 ? -800m : 500m).ToList();

        var primeiro = MonteCarloSimulation.Run(operacoes, Capital, new MonteCarloRequest(Seed: 7))!;
        var segundo = MonteCarloSimulation.Run(operacoes, Capital, new MonteCarloRequest(Seed: 7))!;
        var outro = MonteCarloSimulation.Run(operacoes, Capital, new MonteCarloRequest(Seed: 8))!;

        Assert.Equal(primeiro, segundo);
        Assert.NotEqual(primeiro.ReturnP5Percent, outro.ReturnP5Percent);
    }

    [Fact]
    public void Os_percentis_vem_em_ordem()
    {
        var operacoes = Enumerable.Range(0, 80).Select(i => i % 3 == 0 ? -900m : 600m).ToList();

        var resultado = MonteCarloSimulation.Run(operacoes, Capital)!;

        Assert.True(resultado.ReturnP5Percent <= resultado.ReturnP50Percent);
        Assert.True(resultado.ReturnP50Percent <= resultado.ReturnP95Percent);
    }

    [Theory]
    [InlineData(19)] // abaixo do mínimo
    [InlineData(0)]
    public void Amostra_pequena_nao_vira_numero(int operacoes) =>
        Assert.Null(MonteCarloSimulation.Run(Repetido(500m, operacoes), Capital));

    [Fact]
    public void Sem_patrimonio_nao_ha_percentual() =>
        Assert.Null(MonteCarloSimulation.Run(Repetido(500m, 40), 0m));

    [Fact]
    public void O_veredito_avisa_que_o_sorteio_nao_mede_mudanca_de_regime()
    {
        var resultado = MonteCarloSimulation.Run(Repetido(500m, 40), Capital)!;

        Assert.Contains("não mede mudança de regime", resultado.Verdict, StringComparison.Ordinal);
    }

    [Fact]
    public void Quando_a_maioria_dos_caminhos_e_negativa_o_veredito_diz_que_foi_a_sequencia()
    {
        var operacoes = Enumerable.Range(0, 40).Select(i => i % 5 == 0 ? 1_000m : -300m).ToList();

        var resultado = MonteCarloSimulation.Run(operacoes, Capital)!;

        Assert.True(resultado.NegativePathsPercent >= 50m, $"negativos {resultado.NegativePathsPercent}%");
        Assert.Contains("foi a sequência, não a estratégia", resultado.Verdict, StringComparison.Ordinal);
    }

    [Fact]
    public void O_limite_de_ruina_e_configuravel()
    {
        var operacoes = Enumerable.Range(0, 60).Select(i => i % 4 == 0 ? -1_500m : 700m).ToList();

        var apertado = MonteCarloSimulation.Run(operacoes, Capital, new MonteCarloRequest(RuinDrawdownPercent: 1m))!;
        var largo = MonteCarloSimulation.Run(operacoes, Capital, new MonteCarloRequest(RuinDrawdownPercent: 50m))!;

        Assert.True(apertado.RuinProbabilityPercent > largo.RuinProbabilityPercent);
    }
}

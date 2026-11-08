using RoboB3.Domain.Backtesting;
using RoboB3.Domain.Common;

namespace RoboB3.Domain.Tests;

public class BacktestOverfittingTests
{
    /// <summary>Séries de puro ruído, todas com a mesma distribuição e semente fixa.</summary>
    private static List<ConfigurationSeries> Ruido(int configuracoes, int periodos, int semente = 20261108)
    {
        var sorteio = new Random(semente);
        return Enumerable.Range(0, configuracoes)
            .Select(i => new ConfigurationSeries(
                $"celula-{i}",
                Enumerable.Range(0, periodos).Select(_ => (decimal)((sorteio.NextDouble() * 2) - 1)).ToList()))
            .ToList();
    }

    /// <summary>O PBO que não pode ser nulo, para não checar nulo em toda asserção.</summary>
    private static OverfittingResult Medido(IReadOnlyList<ConfigurationSeries> configuracoes) =>
        BacktestOverfitting.ProbabilityOfOverfitting(configuracoes)
        ?? throw new InvalidOperationException("Esperado um PBO medido.");

    [Fact]
    public void Grade_de_puro_ruido_da_pbo_perto_de_meio()
    {
        // A calibração central do método: sem vantagem em nenhuma célula, a vencedora dentro da
        // amostra tem a MESMA chance de ficar acima ou abaixo da mediana fora, e o PBO tende a 0,5.
        //
        // Uma matriz de ruído sozinha NÃO serve de teste: como as metades são complementares, o que
        // sobra numa falta na outra, e uma matriz específica cai em qualquer lugar entre 0,2 e 0,8
        // (a primeira versão deste teste usava uma só e deu 0,986). A média sobre matrizes
        // independentes concentra a estimativa, e é ela que tem de ficar perto de 0,5.
        const int matrizes = 20;
        var pbos = new List<double>(matrizes);
        var estado = 20261108UL;

        double Proximo()
        {
            // Congruente linear dos Numerical Recipes mais Box-Muller: normal padrão sem arrastar
            // dependência nem depender da implementação de Random, que pode mudar entre versões.
            estado = unchecked((estado * 1664525UL) + 1013904223UL);
            var u = ((estado >> 16) & 0x7FFF) / 32768d;
            estado = unchecked((estado * 1664525UL) + 1013904223UL);
            var v = ((estado >> 16) & 0x7FFF) / 32768d;
            return Math.Sqrt(-2d * Math.Log(u + 1e-12)) * Math.Cos(2d * Math.PI * v);
        }

        for (var m = 0; m < matrizes; m++)
        {
            var grade = Enumerable.Range(0, 8)
                .Select(c => new ConfigurationSeries(
                    $"ruido-{c}",
                    Enumerable.Range(0, 40).Select(_ => (decimal)Math.Round(Proximo(), 6)).ToList()))
                .ToList();

            var resultado = Medido(grade);
            Assert.Equal(70, resultado.Partitions);
            pbos.Add(resultado.ProbabilityOfOverfitting);
        }

        Assert.InRange(pbos.Average(), 0.35, 0.65);
    }

    [Fact]
    public void Celula_que_domina_de_verdade_da_pbo_zero()
    {
        // Uma célula com deriva positiva clara e as outras em ruído: ela vence dentro da amostra em
        // toda partição e continua acima da mediana fora dela. Sobreajuste nenhum a declarar.
        var series = Ruido(6, 40);
        series[0] = new ConfigurationSeries(
            "vencedora-real",
            Enumerable.Range(0, 40).Select(i => 5m + (i % 2 == 0 ? 0.1m : -0.1m)).ToList());

        var resultado = Medido(series);

        Assert.Equal(0d, resultado.ProbabilityOfOverfitting);
        Assert.Contains("vencedora-real (70 de 70)", resultado.MostFrequentWinners);
    }

    [Fact]
    public void A_sobra_que_nao_forma_bloco_sai_pelos_periodos_mais_antigos()
    {
        // 43 períodos em 8 blocos: 3 linhas sobram, e as descartadas são as mais antigas, porque as
        // recentes são justamente as que ainda podem ser conferidas adiante.
        var resultado = Medido(Ruido(4, 43));

        Assert.Equal(40, resultado.PeriodsUsed);
        Assert.Equal(3, resultado.PeriodsDropped);
    }

    [Fact]
    public void O_mesmo_dado_da_sempre_o_mesmo_pbo()
    {
        // Empate resolvido pelo menor índice: sem isso o número muda entre execuções e não é medida.
        var series = Ruido(8, 32);

        Assert.Equal(
            Medido(series).ProbabilityOfOverfitting,
            Medido(series).ProbabilityOfOverfitting);
    }

    [Theory]
    [InlineData(1, 40, 8)]   // uma configuração só: não houve escolha a medir
    [InlineData(4, 6, 8)]    // menos períodos que blocos
    [InlineData(4, 40, 7)]   // blocos ímpares não partem ao meio
    [InlineData(4, 40, 2)]   // menos de 4 blocos
    [InlineData(4, 40, 18)]  // acima do teto
    public void Sem_o_que_medir_devolve_nulo_em_vez_de_um_pbo_qualquer(int configuracoes, int periodos, int blocos) =>
        Assert.Null(BacktestOverfitting.ProbabilityOfOverfitting(Ruido(configuracoes, periodos), blocos));

    [Fact]
    public void Series_de_tamanhos_diferentes_devolvem_nulo()
    {
        // Empilhar séries desalinhadas compararia março de uma com agosto de outra.
        var series = Ruido(3, 40);
        series[1] = new ConfigurationSeries(series[1].Label, series[1].Returns.Take(30).ToList());

        Assert.Null(BacktestOverfitting.ProbabilityOfOverfitting(series));
    }

    [Fact]
    public void Sem_grade_o_limiar_do_acaso_e_zero()
    {
        // Uma tentativa é uma medição, não uma escolha: não há seleção para descontar.
        var resultado = BacktestOverfitting.DeflatedSharpe([1m, 2m, 0.5m, 1.5m, 1m, 2m], trials: 1, varianceOfSharpes: 0.04);

        Assert.NotNull(resultado);
        Assert.Equal(0d, resultado.ChanceThreshold);
    }

    [Fact]
    public void Mais_tentativas_exigem_sharpe_maior_para_a_mesma_conclusao()
    {
        decimal[] retornos = [1m, 2m, 0.5m, 1.5m, 1m, 2m, 0.8m, 1.2m];

        var uma = BacktestOverfitting.DeflatedSharpe(retornos, trials: 1, varianceOfSharpes: 0.04);
        var noventa = BacktestOverfitting.DeflatedSharpe(retornos, trials: 90, varianceOfSharpes: 0.04);

        Assert.NotNull(uma);
        Assert.NotNull(noventa);
        Assert.Equal(uma.ObservedSharpe, noventa.ObservedSharpe, 10);
        Assert.True(noventa.ChanceThreshold > uma.ChanceThreshold);
        Assert.True(noventa.Probability < uma.Probability);
    }

    [Fact]
    public void Sharpe_observado_abaixo_do_limiar_do_acaso_nao_e_vantagem()
    {
        // Retorno médio quase nulo e grade grande: o acaso entrega mais do que foi observado, então a
        // probabilidade de o Sharpe verdadeiro ser positivo cai abaixo da moeda.
        decimal[] quaseZero = [0.01m, -0.01m, 0.02m, -0.02m, 0.01m, -0.005m, 0.015m, -0.012m];

        var resultado = BacktestOverfitting.DeflatedSharpe(quaseZero, trials: 194, varianceOfSharpes: 0.25);

        Assert.NotNull(resultado);
        Assert.True(resultado.ChanceThreshold > resultado.ObservedSharpe);
        Assert.True(resultado.Probability < 0.5);
    }

    [Theory]
    [InlineData(3)]  // menos de quatro observações: assimetria e curtose seriam ruído com nome de momento
    public void Amostra_curta_demais_para_momentos_devolve_nulo(int observacoes) =>
        Assert.Null(BacktestOverfitting.DeflatedSharpe(
            Enumerable.Range(0, observacoes).Select(i => (decimal)i).ToList(), trials: 5, varianceOfSharpes: 0.1));

    [Fact]
    public void Serie_sem_dispersao_devolve_nulo_em_vez_de_dividir_por_zero()
    {
        Assert.Null(BacktestOverfitting.DeflatedSharpe([2m, 2m, 2m, 2m, 2m], trials: 3, varianceOfSharpes: 0.1));
        Assert.Null(BacktestOverfitting.DeflatedSharpe([1m, 2m, 3m, 4m], trials: 3, varianceOfSharpes: -1));
    }

    [Theory]
    [InlineData(0d, 0.5)]
    [InlineData(1.959964d, 0.975)]
    [InlineData(-1.959964d, 0.025)]
    [InlineData(2.326348d, 0.99)]
    public void A_acumulada_normal_bate_com_a_tabela(double z, double esperado) =>
        Assert.Equal(esperado, NormalDistribution.Cdf(z), 6);

    [Theory]
    [InlineData(0.975, 1.959964d)]
    [InlineData(0.025, -1.959964d)]
    [InlineData(0.5, 0d)]
    [InlineData(0.001, -3.090232d)]
    public void A_inversa_da_acumulada_bate_com_a_tabela(double probabilidade, double esperado) =>
        Assert.Equal(esperado, NormalDistribution.InverseCdf(probabilidade), 5);

    [Fact]
    public void Fora_de_zero_a_um_nao_existe_quantil()
    {
        Assert.Equal(double.NegativeInfinity, NormalDistribution.InverseCdf(0));
        Assert.Equal(double.PositiveInfinity, NormalDistribution.InverseCdf(1));
        Assert.True(double.IsNaN(NormalDistribution.InverseCdf(1.5)));
        Assert.True(double.IsNaN(NormalDistribution.InverseCdf(-0.1)));
    }
}

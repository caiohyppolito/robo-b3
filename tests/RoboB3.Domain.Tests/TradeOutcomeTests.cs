using RoboB3.Domain.Learning;

namespace RoboB3.Domain.Tests;

public class TradeOutcomeTests
{
    [Theory]
    [InlineData(10, true)]
    [InlineData(-10, false)]
    [InlineData(0, false)]
    public void Alvo_lucro_olha_so_o_resultado_liquido(decimal lucro, bool esperado) =>
        Assert.Equal(esperado, TradeOutcome.IsWin(LearningTarget.Lucro, lucro, "stop", mae: null, mfe: null));

    [Fact]
    public void Excursao_favoravel_e_positiva_quando_o_preco_andou_mais_a_favor() =>
        Assert.True(TradeOutcome.IsWin(LearningTarget.ExcursaoFavoravel, netProfit: -5m, "stop", mae: -0.3m, mfe: 0.9m));

    [Fact]
    public void Excursao_favoravel_e_negativa_quando_o_preco_andou_mais_contra() =>
        Assert.False(TradeOutcome.IsWin(LearningTarget.ExcursaoFavoravel, netProfit: 5m, "alvo", mae: -1.2m, mfe: 0.4m));

    [Fact]
    public void Excursao_favoravel_separa_operacoes_que_o_lucro_junta()
    {
        // Duas operações com o MESMO prejuízo: uma deu espaço antes de virar, a outra foi contra desde o início.
        // Para o rótulo de lucro são iguais; para o filtro, não: só a segunda deveria ter sido vetada.
        var deuEspaco = TradeOutcome.IsWin(LearningTarget.ExcursaoFavoravel, -100m, "stop", mae: -0.4m, mfe: 1.5m);
        var foiContraDeCara = TradeOutcome.IsWin(LearningTarget.ExcursaoFavoravel, -100m, "stop", mae: -1.5m, mfe: 0.1m);

        Assert.Equal(TradeOutcome.IsWin(LearningTarget.Lucro, -100m, "stop", null, null),
                     TradeOutcome.IsWin(LearningTarget.Lucro, -100m, "stop", null, null));
        Assert.True(deuEspaco);
        Assert.False(foiContraDeCara);
    }

    [Fact]
    public void Sem_excursao_registrada_a_operacao_nao_recebe_rotulo() =>
        Assert.Null(TradeOutcome.IsWin(LearningTarget.ExcursaoFavoravel, 10m, "alvo", mae: null, mfe: null));

    [Theory]
    [InlineData("alvo", true)]
    [InlineData("stop", false)]
    [InlineData("stop (barra ambígua)", false)]
    [InlineData("fim do pregão", false)]
    public void Alvo_antes_do_stop_olha_o_motivo_da_saida(string motivo, bool esperado) =>
        Assert.Equal(esperado, TradeOutcome.IsWin(LearningTarget.AlvoAntesDoStop, 1m, motivo, -0.5m, 0.5m));

    [Fact]
    public void Sem_motivo_de_saida_nao_da_para_dizer_se_o_alvo_veio_antes() =>
        Assert.Null(TradeOutcome.IsWin(LearningTarget.AlvoAntesDoStop, 1m, exitReason: null, -0.5m, 0.5m));
}

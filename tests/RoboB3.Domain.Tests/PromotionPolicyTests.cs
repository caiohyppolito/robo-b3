using RoboB3.Domain.Learning;

namespace RoboB3.Domain.Tests;

public class PromotionPolicyTests
{
    private static ValidationReport Relatorio(int operacoes, double auc) =>
        new(operacoes, auc, BaseWinRatePercent: 60m, FilteredWinRatePercent: 65m,
            BaseAverageReturnPercent: 1m, FilteredAverageReturnPercent: 2m, KeptPercent: 60m);

    private static EconomicTest Economia(decimal candidato = 0.90m, decimal? campeao = null) =>
        new(UnfilteredSharpe: 0.10m, CandidateSharpe: candidato, ChampionSharpe: campeao);

    [Fact]
    public void Auc_alta_em_amostra_pequena_nao_promove()
    {
        // 0,60 em 150 operações: o intervalo de confiança desce abaixo de 0,55, então pode ser sorte.
        var decisao = new PromotionPolicy().Decide(Relatorio(150, 0.60), Economia());

        Assert.False(decisao.PromoteCandidate);
        Assert.Contains("150 operações", decisao.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_mesma_auc_com_amostra_grande_promove() =>
        Assert.True(new PromotionPolicy().Decide(Relatorio(3000, 0.60), Economia()).PromoteCandidate);

    [Fact]
    public void Auc_muito_alta_promove_mesmo_com_amostra_pequena() =>
        Assert.True(new PromotionPolicy().Decide(Relatorio(150, 0.80), Economia()).PromoteCandidate);

    [Fact]
    public void Quanto_menor_a_amostra_mais_conservador_o_piso_da_auc()
    {
        var pequena = PromotionPolicy.AucLowerBound(0.60, 150);
        var grande = PromotionPolicy.AucLowerBound(0.60, 3000);

        Assert.True(pequena < grande, "com menos operações o piso tem de ser mais conservador");
        Assert.True(grande <= 0.60, "o piso nunca passa do valor medido");
        Assert.True(pequena > 0, "o piso não pode ser negativo");
    }

    [Fact]
    public void Auc_abaixo_do_minimo_continua_sendo_recusada_pelo_motivo_de_sempre()
    {
        var decisao = new PromotionPolicy().Decide(Relatorio(3000, 0.50), Economia());

        Assert.False(decisao.PromoteCandidate);
        Assert.Contains("acaso", decisao.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Sem_ganho_de_sharpe_nao_promove() =>
        Assert.False(new PromotionPolicy().Decide(Relatorio(3000, 0.70), Economia(candidato: 0.11m)).PromoteCandidate);

    [Fact]
    public void Modelo_atual_que_perde_para_operar_sem_filtro_e_aposentado()
    {
        var decisao = new PromotionPolicy().Decide(Relatorio(3000, 0.50), Economia(campeao: 0.05m));

        Assert.False(decisao.PromoteCandidate);
        Assert.True(decisao.RetireChampion);
    }
}

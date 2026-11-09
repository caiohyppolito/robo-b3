using RoboB3.Domain.Common;
using RoboB3.Domain.Signals;

namespace RoboB3.Domain.Tests;

/// <summary>
/// A nota de uma fonte de sinais. O teste central é o da taxa de acerto: uma fonte que acerta 80%
/// das vezes e devolve tudo num stop largo tem de pontuar menos que uma que acerta 36% com alvo
/// distante. Se a nota premiasse acerto, premiaria exatamente a fonte errada.
/// </summary>
public class ProviderRankingTests
{
    /// <summary>Risco de 300 pontos de WIN a R$ 0,20 por ponto: R$ 60 por contrato.</summary>
    private const decimal RiscoEmReais = 60m;

    private static SignalOutcome Operacao(
        decimal multiploDoRisco,
        DateTimeOffset saida,
        ResultBasis terreno = ResultBasis.Simulated,
        string fonte = "fonte-a")
    {
        var liquido = Math.Round(multiploDoRisco * RiscoEmReais, 2);
        var sinal = new ParsedSignal(fonte, saida.AddHours(-1), "WIN", SignalDirection.Buy,
            158_500m, 158_200m, [158_900m]);
        return new SignalOutcome(
            sinal,
            liquido > 0 ? SignalResultKind.Target : SignalResultKind.Stop,
            terreno,
            1,
            saida.AddMinutes(-30),
            158_500m,
            saida,
            158_500m + liquido,
            liquido,
            0m,
            liquido,
            multiploDoRisco,
            1,
            false);
    }

    private static List<SignalOutcome> Serie(
        IEnumerable<decimal> multiplos,
        string fonte = "fonte-a",
        ResultBasis terreno = ResultBasis.Simulated,
        int mes = 3)
    {
        var lista = new List<SignalOutcome>();
        var quando = new DateTimeOffset(2026, mes, 2, 11, 0, 0, TimeSpan.FromHours(-3));
        foreach (var multiplo in multiplos)
        {
            lista.Add(Operacao(multiplo, quando, terreno, fonte));
            quando = quando.AddHours(1);
        }

        return lista;
    }

    /// <summary>80% de acerto, cada acerto pagando um quinto do risco e cada erro custando dois.</summary>
    private static List<decimal> AcertaMuitoGanhaPouco() =>
        [.. Enumerable.Range(0, 25).Select(i => i % 5 == 4 ? -2m : 0.2m)];

    /// <summary>36% de acerto, cada acerto pagando dois riscos e cada erro custando meio.</summary>
    private static List<decimal> AcertaPoucoGanhaMuito() =>
        [.. Enumerable.Range(0, 25).Select(i => i % 3 == 0 ? 2m : -0.5m)];

    [Fact]
    public void Acerto_alto_com_expectativa_ruim_perde_para_acerto_baixo_com_alvo_distante()
    {
        var acertadora = ProviderRanking.Build(Serie(AcertaMuitoGanhaPouco()));
        var lucrativa = ProviderRanking.Build(Serie(AcertaPoucoGanhaMuito()));

        // A primeira acerta mais do que o dobro das vezes...
        Assert.Equal(80m, acertadora.WinRatePercent);
        Assert.Equal(36m, lucrativa.WinRatePercent);

        // ...e perde dinheiro, enquanto a segunda ganha.
        Assert.True(acertadora.NetProfit < 0, $"líquido {acertadora.NetProfit}");
        Assert.True(lucrativa.NetProfit > 0, $"líquido {lucrativa.NetProfit}");

        // A nota segue o dinheiro, não o acerto.
        Assert.Equal(0m, acertadora.Score);
        Assert.True(lucrativa.Score > 20m, $"nota {lucrativa.Score}");
    }

    [Fact]
    public void Abaixo_do_minimo_de_operacoes_nao_ha_nota()
    {
        var ficha = ProviderRanking.Build(Serie(Enumerable.Repeat(1m, 10)));

        // Dez acertos seguidos não valem nota: não é nota zero, é amostra insuficiente.
        Assert.Null(ficha.Score);
        Assert.Contains("amostra insuficiente", ficha.Verdict, StringComparison.Ordinal);
        Assert.Equal(10, ficha.Executed);
    }

    [Fact]
    public void O_mesmo_desempenho_com_mais_operacoes_vale_nota_maior()
    {
        var curta = ProviderRanking.Build(Serie(AcertaPoucoGanhaMuito()));
        var longa = ProviderRanking.Build(Serie(
            Enumerable.Range(0, 10).SelectMany(_ => AcertaPoucoGanhaMuito())));

        // Expectativa, acerto e relação risco-retorno são idênticos; só a amostra cresceu.
        Assert.Equal(curta.ExpectancyInR, longa.ExpectancyInR);
        Assert.True(longa.Score > curta.Score * 1.5m, $"curta {curta.Score}, longa {longa.Score}");
    }

    [Fact]
    public void Resultado_simulado_nao_se_soma_a_conta_real()
    {
        var misturado = Serie(Enumerable.Repeat(1m, 10))
            .Concat(Serie(Enumerable.Repeat(1m, 10), terreno: ResultBasis.Real))
            .ToList();

        var erro = Assert.Throws<DomainException>(() => ProviderRanking.Build(misturado));
        Assert.Contains("não se soma", erro.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Ficha_de_mais_de_uma_fonte_e_recusada()
    {
        var misturado = Serie(Enumerable.Repeat(1m, 5))
            .Concat(Serie(Enumerable.Repeat(1m, 5), fonte: "fonte-b"))
            .ToList();

        Assert.Throws<DomainException>(() => ProviderRanking.Build(misturado));
    }

    [Fact]
    public void Fonte_cujos_sinais_nunca_sao_alcancados_fica_sem_nota()
    {
        var sinal = new ParsedSignal("fonte-a", DateTimeOffset.UnixEpoch, "WIN", SignalDirection.Buy,
            158_500m, 158_200m, [158_900m]);
        var naoAlcancados = Enumerable.Range(0, 30)
            .Select(_ => new SignalOutcome(sinal, SignalResultKind.NotTriggered, ResultBasis.Simulated,
                1, null, null, null, null, 0m, 0m, 0m, 0m, 0, false))
            .ToList();

        var ficha = ProviderRanking.Build(naoAlcancados);

        Assert.Equal(0, ficha.Executed);
        Assert.Equal(30, ficha.Announced);
        Assert.Null(ficha.Score);
        Assert.Contains("o mercado não visitou", ficha.Verdict, StringComparison.Ordinal);
    }

    [Fact]
    public void A_proporcao_de_sinais_alcancados_entra_na_ficha()
    {
        var sinal = new ParsedSignal("fonte-a", DateTimeOffset.UnixEpoch, "WIN", SignalDirection.Buy,
            158_500m, 158_200m, [158_900m]);
        var executados = Serie(Enumerable.Repeat(1m, 10));
        var perdidos = Enumerable.Range(0, 10)
            .Select(_ => new SignalOutcome(sinal, SignalResultKind.NotTriggered, ResultBasis.Simulated,
                1, null, null, null, null, 0m, 0m, 0m, 0m, 0, false));

        var ficha = ProviderRanking.Build([.. executados, .. perdidos], unreadable: 4);

        Assert.Equal(20, ficha.Announced);
        Assert.Equal(10, ficha.Executed);
        Assert.Equal(50m, ficha.TriggerRatePercent);
        Assert.Equal(4, ficha.Unreadable);
    }

    [Fact]
    public void Sequencia_maxima_de_perdas_e_contada()
    {
        var ficha = ProviderRanking.Build(Serie([1m, -1m, -1m, -1m, 1m, -1m, -1m]));

        Assert.Equal(3, ficha.MaxConsecutiveLosses);
    }

    [Fact]
    public void Consistencia_olha_mes_a_mes_e_nao_so_o_total()
    {
        // Mesmo total, distribuição diferente: um mês salvando o resultado não é consistência.
        var espalhado = Serie(Enumerable.Repeat(1m, 10), mes: 3)
            .Concat(Serie(Enumerable.Repeat(1m, 10), mes: 4))
            .Concat(Serie(Enumerable.Repeat(1m, 10), mes: 5))
            .ToList();
        var concentrado = Serie(Enumerable.Repeat(-0.5m, 10), mes: 3)
            .Concat(Serie(Enumerable.Repeat(-0.5m, 10), mes: 4))
            .Concat(Serie(Enumerable.Repeat(4m, 10), mes: 5))
            .ToList();

        var fichaEspalhada = ProviderRanking.Build(espalhado);
        var fichaConcentrada = ProviderRanking.Build(concentrado);

        Assert.Equal(3, fichaEspalhada.Months.Count);
        Assert.Equal(100m, fichaEspalhada.PositiveMonthsPercent);
        Assert.Equal(33.3m, fichaConcentrada.PositiveMonthsPercent);
        Assert.True(fichaEspalhada.Score > fichaConcentrada.Score,
            $"espalhada {fichaEspalhada.Score}, concentrada {fichaConcentrada.Score}");
    }

    [Fact]
    public void O_pior_mergulho_sai_da_curva_acumulada()
    {
        // +60, −60, −60, +60: a curva vai a 60, cai a −60 e volta. O mergulho é de 120.
        var ficha = ProviderRanking.Build(Serie([1m, -1m, -1m, 1m]));

        Assert.Equal(120m, ficha.MaxDrawdown);
    }

    [Fact]
    public void O_ranking_coloca_quem_nao_tem_nota_no_fim()
    {
        var comNota = ProviderRanking.Build(Serie(AcertaPoucoGanhaMuito()));
        var semNota = ProviderRanking.Build(Serie(Enumerable.Repeat(5m, 8), fonte: "fonte-b"));

        var ranking = ProviderRanking.Rank([semNota, comNota]);

        // A segunda fonte ganhou cinco riscos em oito operações, e ainda assim vai para o fim: oito
        // operações não medem nada.
        Assert.Null(semNota.Score);
        Assert.Equal("fonte-a", ranking[0].ProviderKey);
        Assert.Equal("fonte-b", ranking[1].ProviderKey);
    }

    [Fact]
    public void Ficha_sem_sinal_nenhum_e_recusada() =>
        Assert.Throws<DomainException>(() => ProviderRanking.Build([]));

    [Fact]
    public void O_veredito_avisa_que_a_nota_nao_autoriza_seguir_a_fonte()
    {
        var ficha = ProviderRanking.Build(Serie(AcertaPoucoGanhaMuito()));

        Assert.Contains("não autoriza seguir", ficha.Verdict, StringComparison.Ordinal);
        Assert.Contains("reconstruído no histórico", ficha.Verdict, StringComparison.Ordinal);
    }
}

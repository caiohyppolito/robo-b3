using RoboB3.Domain.Signals;

namespace RoboB3.Domain.Tests;

/// <summary>
/// A leitura das mensagens de sinal. O que está em teste não é só o caso fácil: é a recusa. Uma
/// mensagem mal lida vira uma posição com o stop no lugar errado, então quando o preço é ambíguo a
/// mensagem precisa ser rejeitada, não adivinhada.
/// </summary>
public class SignalParserTests
{
    private static readonly DateTimeOffset Publicado = new(2026, 3, 2, 10, 0, 0, TimeSpan.FromHours(-3));

    private static SignalParseResult Ler(string texto) =>
        SignalParser.Parse(new SignalMessage("fonte-a", Publicado, texto));

    [Fact]
    public void Le_o_sinal_no_formato_anunciado_pelos_canais()
    {
        // O exemplo exato que os canais publicam: no mini índice o ponto é separador de milhar.
        var resultado = Ler("""
            COMPRA WIN
            Entrada: 158.500
            Stop: 158.200
            Alvo 1: 158.900
            Alvo 2: 159.200
            """);

        Assert.True(resultado.Accepted);
        var sinal = resultado.Signal!;
        Assert.Equal("WIN", sinal.Symbol);
        Assert.Equal(SignalDirection.Buy, sinal.Direction);
        Assert.Equal(158_500m, sinal.Entry);
        Assert.Equal(158_200m, sinal.Stop);
        Assert.Equal([158_900m, 159_200m], sinal.Targets);

        // 400 pontos de alvo contra 300 de risco.
        Assert.Equal(1.33m, sinal.RewardToRisk);
    }

    [Fact]
    public void Na_acao_o_ponto_com_duas_casas_e_decimal()
    {
        var resultado = Ler("COMPRA PETR4 | Entrada: 40.50 | Stop: 39.80 | Alvo: 41.90");

        Assert.True(resultado.Accepted);
        Assert.Equal("PETR4", resultado.Signal!.Symbol);
        Assert.Equal(40.50m, resultado.Signal.Entry);
        Assert.Equal(39.80m, resultado.Signal.Stop);
    }

    [Fact]
    public void Preco_ambiguo_na_acao_e_recusado_em_vez_de_adivinhado()
    {
        // "40.500" numa ação pode ser R$ 40,50 ou R$ 40.500, e as duas leituras caem no tick de um
        // centavo. Não há como decidir, então não há sinal.
        var resultado = Ler("COMPRA PETR4 | Entrada: 40.500 | Stop: 39,80 | Alvo: 41,90");

        Assert.False(resultado.Accepted);
        Assert.Equal("entrada", resultado.Rejection!.Field);
    }

    [Theory]
    // No mini índice (tick de 5 pontos) 158,5 não existe, então o ponto só pode ser milhar.
    [InlineData("158.500", 5, 158_500)]
    [InlineData("158500", 5, 158_500)]
    [InlineData("158.500,00", 5, 158_500)]
    [InlineData("1.234.567", 5, 1_234_567)]
    // No minidólar (tick de 0,5) vale o mesmo raciocínio.
    [InlineData("5.432", 0.5, 5_432)]
    [InlineData("5.432,5", 0.5, 5_432.5)]
    // Na ação (tick de um centavo) duas casas depois do ponto são decimais.
    [InlineData("40.50", 0.01, 40.50)]
    [InlineData("40,50", 0.01, 40.50)]
    [InlineData("40.5", 0.01, 40.5)]
    public void Le_preco_escrito_a_brasileira(string texto, decimal tick, decimal esperado)
    {
        Assert.True(SignalParser.TryParsePrice(texto, tick, out var preco));
        Assert.Equal(esperado, preco);
    }

    [Theory]
    [InlineData("40.500", 0.01)] // as duas leituras cabem no tick: ambíguo
    [InlineData("", 5)]
    [InlineData("abc", 5)]
    [InlineData("0", 5)]
    public void Recusa_preco_que_nao_da_para_ler(string texto, decimal tick) =>
        Assert.False(SignalParser.TryParsePrice(texto, tick, out _));

    [Fact]
    public void Mensagem_sem_stop_nao_vira_sinal()
    {
        var resultado = Ler("COMPRA WIN Entrada: 158.500 Alvo: 158.900");

        Assert.False(resultado.Accepted);
        Assert.Equal("stop", resultado.Rejection!.Field);
    }

    [Fact]
    public void Mensagem_sem_alvo_nao_vira_sinal()
    {
        var resultado = Ler("COMPRA WIN Entrada: 158.500 Stop: 158.200");

        Assert.False(resultado.Accepted);
        Assert.Equal("alvo", resultado.Rejection!.Field);
    }

    [Fact]
    public void Mensagem_sem_ativo_nao_vira_sinal()
    {
        // "ALVO1" tem quatro letras e um número, mas não é código de ação.
        var resultado = Ler("COMPRA Entrada: 40,50 Stop: 39,80 ALVO1: 41,90");

        Assert.False(resultado.Accepted);
        Assert.Equal("ativo", resultado.Rejection!.Field);
    }

    [Fact]
    public void Stop_do_lado_errado_da_entrada_e_recusado()
    {
        // Numa compra o stop fica abaixo da entrada. Acima, a mensagem está trocada ou truncada, e
        // segui-la colocaria a proteção do lado do prejuízo.
        var resultado = Ler("COMPRA WIN Entrada: 158.500 Stop: 158.900 Alvo: 159.200");

        Assert.False(resultado.Accepted);
        Assert.Equal("coerência", resultado.Rejection!.Field);
        Assert.Contains("não cercam a entrada", resultado.Rejection.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Le_venda_com_stop_acima_e_alvo_abaixo()
    {
        var resultado = Ler("""
            VENDA WDO
            Entrada: 5.432,5
            Stop: 5.445,0
            Alvo 1: 5.410,0
            """);

        Assert.True(resultado.Accepted);
        Assert.Equal(SignalDirection.Sell, resultado.Signal!.Direction);
        Assert.Equal("WDO", resultado.Signal.Symbol);
        Assert.Equal(5_432.5m, resultado.Signal.Entry);
        Assert.Equal(5_445.0m, resultado.Signal.Stop);
    }

    [Fact]
    public void A_direcao_vem_da_primeira_palavra_e_nao_do_alvo_de_venda()
    {
        var resultado = Ler("COMPRA WIN Entrada: 158.500 Stop: 158.200 Alvo: 158.900 (venda no alvo)");

        Assert.True(resultado.Accepted);
        Assert.Equal(SignalDirection.Buy, resultado.Signal!.Direction);
    }

    [Fact]
    public void Stop_gain_nao_e_confundido_com_stop_loss()
    {
        var resultado = Ler("COMPRA WIN Entrada: 158.500 Stop loss: 158.200 Stop gain: 158.900");

        Assert.True(resultado.Accepted);
        Assert.Equal(158_200m, resultado.Signal!.Stop);
    }

    [Fact]
    public void O_mesmo_sinal_republicado_tem_a_mesma_impressao_digital()
    {
        const string texto = "COMPRA WIN Entrada: 158.500 Stop: 158.200 Alvo: 158.900";
        var primeiro = SignalParser.Parse(new SignalMessage("fonte-a", Publicado, texto)).Signal!;
        var repetido = SignalParser.Parse(new SignalMessage("fonte-a", Publicado.AddMinutes(10), texto)).Signal!;
        var outro = Ler("COMPRA WIN Entrada: 158.505 Stop: 158.200 Alvo: 158.900").Signal!;

        // O horário não entra: o mesmo sinal reenviado dez minutos depois é o mesmo sinal.
        Assert.Equal(primeiro.Fingerprint, repetido.Fingerprint);
        Assert.NotEqual(primeiro.Fingerprint, outro.Fingerprint);
    }

    [Fact]
    public void Contrato_com_vencimento_vira_a_raiz_do_ativo()
    {
        // O histórico contínuo é gravado por raiz, não por vencimento.
        var resultado = Ler("COMPRA WINZ26 Entrada: 158.500 Stop: 158.200 Alvo: 158.900");

        Assert.True(resultado.Accepted);
        Assert.Equal("WIN", resultado.Signal!.Symbol);
    }

    [Fact]
    public void Mensagem_vazia_nao_vira_sinal() => Assert.False(Ler("   ").Accepted);
}

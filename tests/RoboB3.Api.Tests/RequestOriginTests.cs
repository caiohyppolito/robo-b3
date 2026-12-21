using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RoboB3.Api.Infrastructure;

namespace RoboB3.Api.Tests;

/// <summary>
/// Qual endereco vira a chave de particao do limitador de login, depois que o
/// <see cref="ForwardedHeadersMiddleware"/> real caminhou o <c>X-Forwarded-For</c> sobre a
/// configuracao que o <see cref="RequestOrigin.AddRequestOrigin"/> monta em producao.
/// </summary>
/// <remarks>
/// A configuracao exercitada e a de producao, nao uma copia dela: copia diverge da producao na
/// primeira correcao feita de um lado so.
/// </remarks>
public class RequestOriginTests
{
    private const string Cliente = "203.0.113.7";
    private const string ProxyExterno = "10.0.1.11";
    private const string ProxyDoMeio = "10.0.2.22";
    private const string ProxyInterno = "10.0.3.33";
    private const string Forjado = "198.51.100.200";

    private static ForwardedHeadersOptions Opcoes(params (string Chave, string? Valor)[] config)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(config.Select(c => new KeyValuePair<string, string?>(c.Chave, c.Valor)))
            .Build();

        var services = new ServiceCollection();
        services.AddOptions();
        services.AddRequestOrigin(configuration);

        return services.BuildServiceProvider().GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
    }

    private static async Task<string> ParticaoAsync(
        string? forwardedFor, string conexao, params (string Chave, string? Valor)[] config)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "http";
        context.Connection.RemoteIpAddress = IPAddress.Parse(conexao);

        if (forwardedFor is not null)
            context.Request.Headers["X-Forwarded-For"] = forwardedFor;

        var middleware = new ForwardedHeadersMiddleware(
            _ => Task.CompletedTask,
            NullLoggerFactory.Instance,
            Options.Create(Opcoes(config)));

        await middleware.Invoke(context);

        return RequestOrigin.RateLimitPartition(context);
    }

    /// <summary>
    /// Tres saltos ate o cliente -- a forma da entrada de producao da plataforma desde 17/12/2026.
    /// Com contagem de saltos a caminhada pararia no proxy do meio, e todo cliente cairia na mesma
    /// particao: de novo um balde so.
    /// </summary>
    [Fact]
    public async Task CadeiaDeTresSaltos_ParticionaPeloClienteReal()
    {
        Assert.Equal(Cliente, await ParticaoAsync($"{Cliente}, {ProxyExterno}, {ProxyDoMeio}", ProxyInterno));
    }

    [Fact]
    public async Task UmSaltoSo_ParticionaPeloClienteReal()
    {
        Assert.Equal(Cliente, await ParticaoAsync(Cliente, ProxyExterno));
    }

    /// <summary>
    /// ⚠️ O que o cliente forja fica a ESQUERDA do que a borda acrescentou, e a caminhada para
    /// antes de chegar la. Sem isso, o cliente escolheria uma particao nova a cada requisicao e
    /// teria tentativas de login infinitas.
    /// </summary>
    [Theory]
    [InlineData(Forjado)]
    [InlineData("10.0.0.1")]
    public async Task PrefixoForjado_NaoViraParticao(string forjado)
    {
        var particao = await ParticaoAsync($"{forjado}, {Cliente}, {ProxyExterno}, {ProxyDoMeio}", ProxyInterno);

        Assert.Equal(Cliente, particao);
        Assert.NotEqual(forjado, particao);
    }

    /// <summary>Sem proxy na frente -- o caso do container exposto direto -- nada muda.</summary>
    [Fact]
    public async Task SemCabecalho_ParticionaPeloEnderecoDaConexao()
    {
        Assert.Equal(Cliente, await ParticaoAsync(null, Cliente));
    }

    /// <summary>
    /// Cliente que chega por socket v6 com endereco v4 mapeado nao pode ganhar uma segunda
    /// particao: duas particoes sao o dobro das tentativas.
    /// </summary>
    [Fact]
    public void Ipv4MapeadoEmIpv6_ViraAFormaV4()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:203.0.113.7");

        Assert.Equal(Cliente, RequestOrigin.RateLimitPartition(context));
    }

    [Fact]
    public void SemEnderecoDeConexao_NaoEstoura()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = null;

        Assert.Equal("desconhecido", RequestOrigin.RateLimitPartition(context));
    }

    /// <summary>
    /// ⚠️ A invariante central: a lista de confianca nunca fica vazia. Vazia, o middleware nao
    /// confere proxy nenhum e consome os saltos as cegas -- entao o cliente escolheria a propria
    /// particao com um cabecalho so.
    /// </summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("nao-e-cidr", "nao-e-cidr")]
    [InlineData("10.0.0.0/nao-e-prefixo", "   ")]
    public void DeclaracaoInvalida_CaiNasFaixasPrivadas(string? secao, string? variavel)
    {
        var opcoes = Opcoes(
            ("RateLimiting:TrustedProxyNetworks:0", secao),
            (TrustedProxyNetworks.Variable, variavel));

        Assert.NotEmpty(opcoes.KnownIPNetworks);
        Assert.Null(opcoes.ForwardLimit);
        Assert.Empty(opcoes.KnownProxies);
    }

    /// <summary>
    /// Faixa publica de proxy nosso -- um CDN ou WAF na frente da borda. Sem declarar, a caminhada
    /// para nele, porque endereco publico nao e proxy nosso por presuncao.
    /// </summary>
    [Fact]
    public async Task ProxyPublicoSoEAtravessadoQuandoDeclarado()
    {
        const string cdn = "198.51.100.10";
        var cadeia = $"{Cliente}, {cdn}, {ProxyExterno}";

        Assert.Equal(cdn, await ParticaoAsync(cadeia, ProxyDoMeio));
        Assert.Equal(Cliente, await ParticaoAsync(
            cadeia, ProxyDoMeio,
            ("RateLimiting:TrustedProxyNetworks:0", "198.51.100.0/24"),
            ("RateLimiting:TrustedProxyNetworks:1", "10.0.0.0/8")));
    }

    /// <summary>
    /// ⚠️ A declaracao SUBSTITUI o padrao, nao soma a ele -- e e por isso que o teste acima declara
    /// tambem a faixa privada. Declarar so o CDN deixa de confiar nos proxies da propria entrada, e
    /// a caminhada volta a parar neles: todo cliente na mesma particao. E a armadilha da chave, e
    /// esta aqui para quem for configura-la encontra-la antes de producao.
    /// </summary>
    [Fact]
    public async Task DeclararSoOCdn_DeixaDeConfiarNaEntrada()
    {
        const string cdn = "198.51.100.10";
        var cadeia = $"{Cliente}, {cdn}, {ProxyExterno}";

        Assert.Equal(ProxyDoMeio, await ParticaoAsync(
            cadeia, ProxyDoMeio, ("RateLimiting:TrustedProxyNetworks:0", "198.51.100.0/24")));
    }

    /// <summary>
    /// ⚠️ CGNAT fica de fora de proposito: operadora movel brasileira entrega CLIENTE em
    /// 100.64.0.0/10, e trata-la como proxy nosso deixaria o cliente declarar a propria origem.
    /// </summary>
    [Fact]
    public async Task Cgnat_NaoERedeConfiavel()
    {
        Assert.Equal("100.64.0.1", await ParticaoAsync($"{Cliente}, 100.64.0.1", ProxyInterno));
    }
}

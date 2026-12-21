using IPNetwork = System.Net.IPNetwork;

namespace RoboB3.Api.Infrastructure;

/// <summary>
/// Redes de proxy confiaveis para a caminhada do <c>X-Forwarded-For</c>.
/// </summary>
/// <remarks>
/// <para>
/// A confianca e <b>declarada</b>, nao contada. Ate 20/12/2026 esta aplicacao nao tinha
/// configuracao nenhuma de forwarded headers -- o <c>Connection.RemoteIpAddress</c> era o endereco
/// de quem abriu a conexao com o container, e atras de qualquer proxy isso e o endereco do proxy.
/// Os dois paragrafos abaixo sao por que a correcao nao foi simplesmente ligar o
/// <c>UseForwardedHeaders</c> com o padrao dele.
/// </para>
/// <para>
/// <b>(1) Contar saltos amarra a aplicacao a topologia.</b> Com <c>ForwardLimit = 1</c> a leitura
/// para na primeira entrada da direita, o que so acerta atras de <b>exatamente um</b> proxy. A
/// entrada de producao tem tres desde 17/12/2026 -- <c>ALB externo -> FortiGate -> ALB interno</c>
/// -- e ali a entrada mais a direita e o endereco do proxy interno, <b>o mesmo para todos os
/// clientes</b>. Para um whitelist de IP isso nao e uma imprecisao: ou o endereco do proxy nao esta
/// na lista e <b>toda</b> requisicao legitima leva 403, ou alguem o acrescentou a lista e o portao
/// passou a aceitar qualquer origem que alcance a aplicacao. Na <c>conta-digital-api</c>, que tinha
/// a mesma regra num limitador, o efeito foram 23.196 respostas 429 num contador unico em
/// 17/12/2026 -- a cadeia ERA lida, o endereco so era o errado, e nada ficava vermelho.
/// </para>
/// <para>
/// <b>(2) Lista vazia nao e padrao conservador, e ausencia de conferencia.</b> O
/// <c>ForwardedHeadersMiddleware</c> so confere proxy confiavel quando ha ao menos uma rede ou
/// proxy declarado (<c>checkKnownIps = KnownProxies.Count > 0 || KnownNetworks.Count > 0</c>); com
/// as duas vazias ele consome os saltos <b>as cegas</b>. Era por isso que o comentario anterior
/// precisava exigir, como precondicao de seguranca, que a aplicacao nunca fosse alcancavel sem
/// passar pelo balanceador: sem conferencia nenhuma, quem chegasse a porta do container escolhia o
/// proprio IP com uma entrada so. A precondicao continua valendo como defesa em profundidade, mas
/// deixou de ser a unica.
/// </para>
/// <para>
/// Hoje <c>ForwardLimit</c> e nulo e quem decide e esta lista: o middleware caminha da direita para
/// a esquerda enquanto o endereco for de rede confiavel e <b>para no primeiro que nao e</b> -- o
/// que a borda escreveu. O padrao sao as faixas privadas, que cobrem ALB em VPC, rede do Compose e
/// loopback; a secao <c>RateLimiting:TrustedProxyNetworks</c> (ou a variavel de ambiente
/// <see cref="Variable"/>, o mesmo nome dos demais servicos da plataforma) declara faixa de proxy
/// <b>nosso</b> que esteja fora delas, como um CDN ou WAF de endereco publico na frente da borda.
/// Declaracao invalida cai no padrao em vez de derrubar o boot, e a lista <b>nunca</b> fica vazia.
/// </para>
/// <para>
/// ⚠️ <b>A declaracao SUBSTITUI o padrao, nao soma a ele.</b> Quem declarar so o CDN deixa de
/// confiar nos proxies da propria entrada, e a caminhada volta a parar neles -- todo cliente na
/// mesma particao, que e o defeito que esta classe existe para fechar. Declare as faixas privadas
/// junto. Fixado em <c>DeclararSoOCdn_DeixaDeConfiarNaEntrada</c>.
/// </para>
/// <para>
/// ⚠️ CGNAT (<c>100.64.0.0/10</c>) fica de fora de proposito: operadora movel brasileira entrega
/// cliente nessa faixa, e trata-la como proxy nosso faria a caminhada atravessar o endereco do
/// proprio cliente -- e, num whitelist, aceitar como origem o que o cliente escreveu.
/// </para>
/// </remarks>
public static class TrustedProxyNetworks
{
    /// <summary>Variavel de ambiente que declara as redes, compartilhada com os demais servicos.</summary>
    public const string Variable = "SHARKLAB_TRUSTED_PROXY_NETWORKS";

    /// <summary>
    /// Nome da chave que contava saltos. Nao governa mais nada; fica registrada para ninguem a
    /// reintroduzir.
    /// </summary>
    public const string ForwardLimitKeyObsolete = "RateLimiting:ForwardLimit";

    /// <summary>Faixas privadas, usadas quando nada e declarado.</summary>
    public static IReadOnlyList<string> Default { get; } =
    [
        "10.0.0.0/8",
        "172.16.0.0/12",
        "192.168.0.0/16",
        "127.0.0.0/8",
        "::1/128",
        "fc00::/7"
    ];

    /// <summary>
    /// Resolve as redes confiaveis: a secao vence a variavel de ambiente, e as duas vencem o
    /// padrao. Entrada que nao e CIDR e descartada; se nao sobrar nenhuma, vale o padrao.
    /// </summary>
    public static IReadOnlyList<IPNetwork> Read(IEnumerable<string>? fromSection, string? fromVariable)
    {
        var declared = Parse(fromSection);
        if (declared.Count > 0)
            return declared;

        declared = Parse(Split(fromVariable));

        return declared.Count > 0 ? declared : Parse(Default);
    }

    private static string[] Split(string? declared) =>
        string.IsNullOrWhiteSpace(declared)
            ? []
            : declared.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static List<IPNetwork> Parse(IEnumerable<string>? declared)
    {
        var networks = new List<IPNetwork>();

        foreach (var entry in declared ?? [])
        {
            if (string.IsNullOrWhiteSpace(entry))
                continue;

            if (IPNetwork.TryParse(entry.Trim(), out var network))
                networks.Add(network);
        }

        return networks;
    }
}

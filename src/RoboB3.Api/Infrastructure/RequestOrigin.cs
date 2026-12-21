using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using IPNetwork = System.Net.IPNetwork;

namespace RoboB3.Api.Infrastructure;

/// <summary>
/// De onde a requisicao veio: a configuracao do <see cref="ForwardedHeadersMiddleware"/> e a chave
/// de particao que o limitador usa.
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b>O limitador de login nao tinha particao nenhuma.</b> O
/// <c>options.AddFixedWindowLimiter("login", …)</c> cria <b>um</b> balde para o endpoint inteiro:
/// os 5 por minuto eram 5 no mundo, nao 5 por cliente. Uma rajada de seis tentativas -- de
/// qualquer origem, inclusive acidental -- deixava <c>/api/auth/login</c> em 429 para todo mundo
/// ate a janela virar. E isso e o oposto do que um limitador de login existe para fazer: ele deve
/// encarecer a tentativa de quem ataca, nao dar a quem ataca um jeito barato de trancar a porta
/// dos outros. Agora a particao e o endereco de origem.
/// </para>
/// <para>
/// E a particao so vale o que o endereco valer: com o <c>X-Forwarded-For</c> lido sem conferir de
/// onde a conexao veio, o cliente escolhe a propria particao com um cabecalho e volta a ter
/// tentativas infinitas; sem ler o cabecalho atras de um proxy, todos caem na mesma particao e
/// volta o balde unico. Ver <see cref="TrustedProxyNetworks"/>.
/// </para>
/// </remarks>
internal static class RequestOrigin
{
    /// <summary>
    /// Configura a resolucao do endereco de origem. Precisa ser aplicada pelo
    /// <c>UseForwardedHeaders</c> como <b>primeiro</b> middleware: o que vier antes dele enxerga
    /// o endereco do proxy.
    /// </summary>
    public static IServiceCollection AddRequestOrigin(this IServiceCollection services, IConfiguration configuration)
    {
        var networks = TrustedProxyNetworks.Read(
            configuration.GetSection("RateLimiting:TrustedProxyNetworks").Get<string[]>(),
            configuration[TrustedProxyNetworks.Variable]);

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

            // Nulo de proposito: quem delimita a caminhada e a lista de redes, e nao uma contagem
            // de saltos, que so acerta atras de um numero fixo de proxies.
            options.ForwardLimit = null;

            // Limpa o padrao (que confia so em loopback) e declara as redes. ⚠️ A lista NUNCA pode
            // ficar vazia: vazia, o middleware nao confere proxy nenhum e consome os saltos as
            // cegas. Read() garante isso.
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();

            foreach (var network in networks)
                options.KnownIPNetworks.Add(network);
        });

        return services;
    }

    /// <summary>
    /// A chave de particao do limitador: o endereco de origem ja resolvido, ou
    /// <c>"desconhecido"</c> quando nem a conexao e legivel.
    /// </summary>
    /// <remarks>
    /// Normaliza IPv4 mapeado em IPv6 (<c>::ffff:203.0.113.7</c>) para a forma v4, senao o mesmo
    /// cliente teria duas particoes conforme o socket -- e duas particoes sao o dobro das
    /// tentativas.
    /// </remarks>
    public static string RateLimitPartition(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;

        if (address is null)
            return "desconhecido";

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        return address.ToString();
    }
}

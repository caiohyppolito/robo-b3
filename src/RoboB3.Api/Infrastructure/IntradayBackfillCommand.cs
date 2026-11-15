using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RoboB3.Application;
using RoboB3.Application.Paper;
using RoboB3.Domain.MarketData;
using RoboB3.Infrastructure;
using RoboB3.Infrastructure.Persistence;

namespace RoboB3.Api.Infrastructure;

/// <summary>
/// Puxa histórico intradiário fundo do MetaTrader 5 e grava no banco, imprimindo o que cada série passou
/// a cobrir.
///
/// <para>Existe porque histórico intradiário <b>não se recupera depois</b>: o MetaTrader entrega o que o
/// terminal baixou, e a janela só encolhe com o tempo. O endpoint <c>POST /api/market/backfill</c> faz o
/// mesmo, mas exige token do painel; aqui roda com a configuração do próprio projeto, sem login.</para>
///
/// <para>Acima de um teto o MetaTrader devolve <b>vazio em vez do que tem</b>
/// (<see cref="IntradayIngestionService.MaxBackfillBars"/>), então pedir mais pode trazer menos. O número
/// impresso é o que ficou gravado, não o que foi pedido.</para>
///
/// <para>Uso: <c>dotnet run --project src/RoboB3.Api -- coletar-intradiario 60000</c></para>
/// </summary>
internal static class IntradayBackfillCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var bars = args.Length > 1 && int.TryParse(args[1], CultureInfo.InvariantCulture, out var pedido)
            ? pedido
            : 60_000;

        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddApplication();
        builder.Services.AddInfrastructure(builder.Configuration);
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();

        var feed = scope.ServiceProvider.GetRequiredService<RoboB3.Application.Abstractions.IMarketDataFeed>();
        var status = await feed.GetStatusAsync(CancellationToken.None);
        if (!status.Connected)
        {
            Console.Error.WriteLine($"MetaTrader 5 desconectado: {status.Message} Nada coletado.");
            return 1;
        }

        Console.WriteLine($"Conta {status.Login} em {status.Server} ({status.Company}).");
        Console.WriteLine($"Pedindo {bars} barras por série. Acima do teto do MetaTrader isso volta vazio, não truncado.");

        var saved = await scope.ServiceProvider.GetRequiredService<IntradayIngestionService>()
            .IngestAsync(bars, CancellationToken.None);
        Console.WriteLine($"Barras gravadas ou atualizadas: {saved}");

        var db = scope.ServiceProvider.GetRequiredService<RoboB3DbContext>();
        var cobertura = await db.Candles
            .GroupBy(c => new { c.Symbol, c.Timeframe })
            .Select(g => new
            {
                g.Key.Symbol,
                g.Key.Timeframe,
                Barras = g.Count(),
                Primeira = g.Min(c => c.OpenTime),
                Ultima = g.Max(c => c.OpenTime),
            })
            .OrderBy(x => x.Symbol).ThenBy(x => x.Timeframe)
            .ToListAsync();

        Console.WriteLine();
        Console.WriteLine("| ativo | tempo | barras | de | até |");
        Console.WriteLine("| --- | --- | --: | --- | --- |");
        foreach (var linha in cobertura.Where(x => x.Timeframe != Timeframe.D1))
        {
            Console.WriteLine($"| {linha.Symbol} | {linha.Timeframe} | {linha.Barras} | " +
                $"{linha.Primeira:dd/MM/yyyy} | {linha.Ultima:dd/MM/yyyy} |");
        }

        return 0;
    }
}

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RoboB3.Application.Abstractions;
using RoboB3.Application.Backtesting;
using RoboB3.Application.Execution;
using RoboB3.Application.Learning;
using RoboB3.Domain.Analysis;
using RoboB3.Domain.Audit;
using RoboB3.Domain.Backtesting;
using RoboB3.Domain.Common;
using RoboB3.Domain.Execution;
using RoboB3.Domain.Learning;
using RoboB3.Domain.MarketData;
using RoboB3.Domain.Paper;
using RoboB3.Domain.Risk;
using RoboB3.Domain.Strategies;
using RoboB3.Domain.Trading;

namespace RoboB3.Application.Paper;

public sealed record CycleReport(bool FeedConnected, int Opened, int Closed, IReadOnlyList<string> Messages);

/// <summary>
/// Um ciclo de operação, com as mesmas regras do backtest e no modo de execução vigente
/// (simulado, MT5 demo ou MT5 real):
/// confere a conta e concilia as posições com a corretora, marca a mercado, executa stops e o encerramento
/// de day trade, e avalia cada alocação só quando fecha uma barra nova. Entradas passam pela IA (se ativada)
/// e pelo <see cref="RiskManager"/>; saídas nunca são bloqueadas. Qualquer divergência trava o robô.
/// </summary>
public sealed partial class PaperTradingService(
    IMarketDataFeed feed,
    IPaperRepository paper,
    IStrategyAssignmentRepository assignments,
    IAssetRepository assets,
    ITradingStateRepository tradingState,
    IRiskSettingsRepository riskSettings,
    ITradeJournalRepository journal,
    IExecutionSettingsRepository executionSettings,
    IOrderExecutorFactory executors,
    IOrderIntentRepository intents,
    ITradingLock tradingLock,
    LearningService learning,
    IAuditLog audit,
    IUnitOfWork unitOfWork,
    IOptions<PaperTradingOptions> paperOptions,
    IOptions<BacktestOptions> backtestOptions,
    IOptions<TradingCapitalOptions> capitalOptions,
    IOptions<ExecutionOptions> executionOptions,
    TimeProvider clock,
    ILogger<PaperTradingService> logger)
{
    public const string Actor = "robo";

    public async Task<CycleReport> RunCycleAsync(CancellationToken cancellationToken)
    {
        // Um ciclo por vez (worker e botão "rodar agora"): dois ciclos simultâneos poderiam enviar a mesma ordem duas vezes.
        await using var held = await tradingLock.TryAcquireAsync(TimeSpan.Zero, cancellationToken);
        if (held is null)
        {
            return new CycleReport(true, 0, 0, ["Outro ciclo está em andamento; este foi ignorado."]);
        }

        return await RunCycleLockedAsync(cancellationToken);
    }

    private async Task<CycleReport> RunCycleLockedAsync(CancellationToken cancellationToken)
    {
        var status = await feed.GetStatusAsync(cancellationToken);
        var mode = (await executionSettings.GetAsync(cancellationToken)).Mode;
        if (!status.Connected)
        {
            return new CycleReport(false, 0, 0, [$"MetaTrader 5 desconectado: {status.Message}"]);
        }

        var cycle = await StartCycleAsync(mode, cancellationToken);
        var mismatch = ExecutionPolicy.FindAccountMismatch(
            mode, status.Connected, status.IsDemo, status.Login, executionOptions.Value.ExpectedLogin);
        if (mismatch is not null)
        {
            // Auditar na transição, não a cada ciclo: a conferência roda sempre, e um registro por
            // ciclo encheria a trilha com a mesma linha até esconder o que importa. Quem já parou por
            // outro motivo e tem a conta errada aparece na mensagem e no log, que repetem sem custo.
            if (!cycle.State.IsHalted)
            {
                audit.Record(new AuditEntry("conta.divergente", Actor, mismatch, cycle.Now));
            }

            // Este ciclo volta aqui: sem logar, um robô parado por conta errada não deixa rastro em
            // arquivo nenhum — e foi justamente a falha silenciosa que motivou esta conferência.
            cycle.Messages.Add(mismatch);
            LogMessage(mode.Describe(), mismatch);
            Halt(cycle, mismatch);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return new CycleReport(true, 0, 0, cycle.Messages);
        }

        await ReconcileAsync(cycle, cancellationToken);
        await MarkToMarketAsync(cycle, cancellationToken);
        await ApplyStopsAsync(cycle, cancellationToken);
        await ApplyDayTradeCloseAsync(cycle, cancellationToken);

        foreach (var assignment in cycle.Assignments.Where(a => a.IsEnabled))
        {
            try
            {
                await EvaluateAssignmentAsync(cycle, assignment, cancellationToken);
            }
            catch (Exception ex) when (ex is DomainException or HttpRequestException or InvalidOperationException)
            {
                cycle.Messages.Add($"{assignment.Symbol}/{assignment.StrategyKey}: {ex.Message}");
            }
        }

        foreach (var decision in cycle.Decisions)
        {
            paper.AddDecision(decision);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        foreach (var message in cycle.Messages)
        {
            LogMessage(mode.Describe(), message);
        }

        return new CycleReport(true, cycle.Opened, cycle.Closed, cycle.Messages);
    }

    /// <summary>Encerramento manual a mercado. Sempre permitido: reduzir risco nunca é bloqueado.</summary>
    public async Task ClosePositionAsync(Guid positionId, string actor, CancellationToken cancellationToken)
    {
        await using var held = await AcquireForManualActionAsync(cancellationToken);
        var mode = (await executionSettings.GetAsync(cancellationToken)).Mode;
        var cycle = await StartCycleAsync(mode, cancellationToken);
        var position = cycle.Positions.FirstOrDefault(p => p.Id == positionId)
            ?? throw new DomainException("Posição não encontrada.");
        var quote = await feed.GetQuoteAsync(position.ContractSymbol, cancellationToken);
        if (!await CloseAsync(cycle, position, quote, "manual", cancellationToken))
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            throw new DomainException(cycle.Messages.LastOrDefault() ?? "A corretora não executou o encerramento.");
        }

        audit.Record(new AuditEntry("operacao.posicao-encerrada", actor, $"{position.ContractSymbol} {position.Quantity} ({mode.Describe()})", cycle.Now));
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Zera o livro do modo vigente. Exige o robô travado e nenhuma posição aberta.</summary>
    public async Task ResetAsync(string actor, CancellationToken cancellationToken)
    {
        await using var held = await AcquireForManualActionAsync(cancellationToken);
        var mode = (await executionSettings.GetAsync(cancellationToken)).Mode;
        if (!(await tradingState.GetAsync(cancellationToken)).IsHalted)
        {
            throw new DomainException("Trave o robô antes de reiniciar a conta.");
        }

        if ((await paper.ListPositionsAsync(mode, cancellationToken)).Count > 0)
        {
            throw new DomainException("Encerre as posições abertas antes de reiniciar a conta.");
        }

        await paper.ResetAsync(mode, cancellationToken);
        audit.Record(new AuditEntry("operacao.conta-reiniciada", actor, mode.Describe(), clock.GetUtcNow()));
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Botão de emergência: trava o robô (nenhuma entrada nova) e encerra a mercado TODAS as posições do modo atual.
    /// Posições que a corretora não encerrar continuam abertas e listadas no relatório; o robô segue travado.
    /// </summary>
    public async Task<CycleReport> FlattenAllAsync(string actor, CancellationToken cancellationToken)
    {
        await using var held = await AcquireForManualActionAsync(cancellationToken);
        var mode = (await executionSettings.GetAsync(cancellationToken)).Mode;
        var cycle = await StartCycleAsync(mode, cancellationToken);
        Halt(cycle, $"Zerar tudo acionado por {actor}.");
        foreach (var position in cycle.Positions.ToList())
        {
            try
            {
                var quote = await feed.GetQuoteAsync(position.ContractSymbol, cancellationToken);
                await CloseAsync(cycle, position, quote, "zerar tudo", cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                cycle.Messages.Add($"{position.ContractSymbol}: sem cotação para encerrar ({ex.Message}). Encerre manualmente no MT5.");
            }
        }

        audit.Record(new AuditEntry("emergencia.zerar-tudo", actor,
            $"{mode.Describe()}: {cycle.Closed} encerradas, {cycle.Positions.Count} ainda abertas", cycle.Now));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new CycleReport(true, 0, cycle.Closed, cycle.Messages);
    }

    private async Task<IAsyncDisposable> AcquireForManualActionAsync(CancellationToken cancellationToken) =>
        await tradingLock.TryAcquireAsync(TimeSpan.FromSeconds(20), cancellationToken)
        ?? throw new DomainException("Um ciclo de operação está demorando; tente de novo em alguns segundos.");

    private async Task<Cycle> StartCycleAsync(ExecutionMode mode, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var executor = executors.For(mode);
        var account = await paper.GetAccountAsync(mode, cancellationToken);
        if (account is null)
        {
            // No MT5, o livro começa com o patrimônio real da conta; na simulação, com o capital configurado.
            var capital = await executor.GetEquityAsync(cancellationToken) ?? capitalOptions.Value.InitialCapital;
            account = PaperAccount.Open(capital, now, mode);
            paper.AddAccount(account);
        }

        return new Cycle(
            now,
            mode,
            executor,
            account,
            await paper.ListPositionsAsync(mode, cancellationToken),
            await assignments.ListAsync(cancellationToken),
            (await assets.ListAsync(onlyActive: false, cancellationToken)).ToDictionary(a => a.Symbol),
            await tradingState.GetAsync(cancellationToken),
            (await riskSettings.GetAsync(cancellationToken)).Limits);
    }

    /// <summary>
    /// Compara o livro do robô com a corretora. Posição encerrada lá (ex.: stop na corretora) é encerrada aqui
    /// ao preço real; posição do robô na corretora sem registro interno, ou com volume diferente, trava o robô.
    /// </summary>
    private async Task ReconcileAsync(Cycle cycle, CancellationToken cancellationToken)
    {
        var broker = await cycle.Executor.GetPositionsAsync(cancellationToken);
        await RecoverPendingOrdersAsync(cycle, broker, cancellationToken);
        if (broker is null)
        {
            return;
        }

        var byTicket = broker.ToDictionary(b => b.Ticket);
        foreach (var position in cycle.Positions.ToList())
        {
            if (position.BrokerTicket is not { } ticket)
            {
                Halt(cycle, $"Posição {position.ContractSymbol} sem ticket da corretora.");
                continue;
            }

            if (!byTicket.TryGetValue(ticket, out var match))
            {
                var price = await cycle.Executor.GetClosingPriceAsync(ticket, cancellationToken) ?? position.MarkPrice;
                RecordClose(cycle, position, price, "encerrada na corretora");
                continue;
            }

            if (match.Volume != position.Quantity)
            {
                Halt(cycle, $"Volume divergente em {position.ContractSymbol}: robô {position.Quantity}, corretora {match.Volume}.");
                continue;
            }

            await ReconcileStopAsync(cycle, position, match, cancellationToken);
        }

        var known = cycle.Positions.Select(p => p.BrokerTicket).ToHashSet();
        foreach (var unknown in broker.Where(b => b.IsRobot && !known.Contains(b.Ticket)))
        {
            Halt(cycle, $"Posição do robô na corretora sem registro interno: {unknown.Symbol} {unknown.Volume} (ticket {unknown.Ticket}).");
        }
    }

    /// <summary>
    /// Confere o stop do livro contra o que está instalado na corretora, e faz a catraca contar do stop que
    /// realmente protege o dinheiro.
    ///
    /// <para>Enquanto o robô é o único que mexe na posição os dois são o mesmo número. Quando alguém mexe por
    /// fora — mão no terminal, outra ferramenta, posição adotada depois de um reinício — eles divergem:</para>
    ///
    /// <list type="bullet">
    /// <item><description>corretora MAIS protetiva: o livro se corrige e passa a contar dela. Sem isso, a
    /// fórmula aprovaria como "melhora" um stop que na corretora é pior.</description></item>
    /// <item><description>corretora MAIS FROUXA: reinstala o stop do livro antes de arrastar qualquer coisa.
    /// Se a corretora recusar, a posição NÃO é encerrada — ali ainda existe proteção instalada, e trocar
    /// prejuízo limitado por prejuízo certo seria pior.</description></item>
    /// <item><description>sem stop na corretora: tenta instalar. Enquanto não houver, a posição está
    /// protegida só pelo stop que o robô vigia, que depende deste processo no ar.</description></item>
    /// </list>
    /// </summary>
    private async Task ReconcileStopAsync(Cycle cycle, PaperPosition position, BrokerPosition match, CancellationToken cancellationToken)
    {
        var tick = InstrumentSpec.TickSizeFor(position.Symbol);
        var reconciliation = ProtectionPolicy.Reconcile(position.Direction, position.Stop, match.StopLoss, tick);
        if (reconciliation.Kind == StopDivergence.None)
        {
            return;
        }

        if (reconciliation.Kind == StopDivergence.BrokerMoreProtective && reconciliation.BookStop is { } adopted)
        {
            position.AdoptBrokerStop(adopted);
            cycle.Messages.Add($"{position.ContractSymbol}: {reconciliation.Message}.");
            audit.Record(new AuditEntry("stop.conciliado", Actor, $"{position.ContractSymbol}: {reconciliation.Message}", cycle.Now));
            return;
        }

        if (!reconciliation.NeedsReinstall || reconciliation.BookStop is not { } restore)
        {
            cycle.Messages.Add($"{position.ContractSymbol}: {reconciliation.Message}.");
            return;
        }

        var reinstalled = position.BrokerTicket is { } ticket
            && await cycle.Executor.UpdateStopAsync(position.ContractSymbol, ticket, restore, cancellationToken);
        var outcome = reinstalled ? "reinstalado" : "a corretora recusou a reinstalação; o robô segue vigiando o stop";
        cycle.Messages.Add($"{position.ContractSymbol}: {reconciliation.Message} — {outcome}.");
        audit.Record(new AuditEntry("stop.reinstalado", Actor,
            $"{position.ContractSymbol}: {reconciliation.Message} — {outcome}", cycle.Now));
    }

    /// <summary>
    /// Ordens que ficaram sem resposta (o processo caiu entre o envio e o registro). Com a trava de ciclo,
    /// toda intenção pendente no início de um ciclo é de uma execução interrompida. Nada é reenviado:
    /// uma entrada encontrada na corretora é adotada pelo livro; o resto é marcado como não confirmado.
    /// </summary>
    private async Task RecoverPendingOrdersAsync(Cycle cycle, IReadOnlyList<BrokerPosition>? broker, CancellationToken cancellationToken)
    {
        var pending = await intents.ListOpenAsync(cycle.Mode, cancellationToken);
        if (pending.Count == 0)
        {
            return;
        }

        var known = cycle.Positions.Select(p => p.BrokerTicket).OfType<long>().ToHashSet();
        foreach (var intent in pending)
        {
            if (broker is null)
            {
                intent.MarkUnconfirmed("Simulação interrompida antes de registrar a ordem; nada foi executado.", cycle.Now);
                continue;
            }

            var match = intent.Purpose == OrderPurpose.Entry
                ? broker.FirstOrDefault(b => b.IsRobot && !known.Contains(b.Ticket) && b.Symbol == intent.Symbol && b.Side == intent.Side && b.Volume == intent.Quantity)
                : null;
            var assignment = cycle.Assignments.FirstOrDefault(a => a.Id == intent.AssignmentId);
            if (match is not null && assignment is not null && cycle.Assets.TryGetValue(assignment.Symbol, out var asset))
            {
                var direction = intent.Side == OrderSide.Buy ? PositionDirection.Long : PositionDirection.Short;
                var (position, fill) = cycle.Account.OpenPosition(assignment.Id, InstrumentSpec.For(asset), match.Symbol, intent.StrategyKey ?? assignment.StrategyKey,
                    direction, match.Volume, match.Price, match.StopLoss ?? intent.StopLoss, backtestOptions.Value.Costs(), null, null, cycle.Now, match.Ticket);
                paper.AddPosition(position);
                paper.AddFill(fill);
                cycle.Positions.Add(position);
                known.Add(match.Ticket);
                intent.Recover(match.Price, match.Volume, match.Ticket, cycle.Now);
                intent.LinkPosition(position.Id);
                audit.Record(new AuditEntry("ordem.recuperada", Actor, $"{match.Symbol} {match.Volume} ticket {match.Ticket} (id {intent.ClientOrderId})", cycle.Now));
                cycle.Messages.Add($"{match.Symbol}: posição encontrada na corretora após reinício e adotada pelo livro (ticket {match.Ticket}).");
                continue;
            }

            var outcome = intent.Purpose == OrderPurpose.Entry
                ? "Sem posição correspondente na corretora: considerada não executada."
                : "Encerramento sem confirmação: a conciliação deste ciclo decide pela posição na corretora.";
            intent.MarkUnconfirmed(outcome, cycle.Now);
            audit.Record(new AuditEntry("ordem.nao-confirmada", Actor, $"{intent.Symbol} {intent.Side} {intent.Quantity} (id {intent.ClientOrderId}): {outcome}", cycle.Now));
        }
    }

    private async Task MarkToMarketAsync(Cycle cycle, CancellationToken cancellationToken)
    {
        foreach (var position in cycle.Positions)
        {
            if (await FreshQuoteAsync(cycle, position.ContractSymbol, cancellationToken) is { } quote)
            {
                position.UpdateMark(quote.Last, quote.Time);
            }
        }

        cycle.Account.Refresh(cycle.Account.Equity(cycle.Positions), B3Calendar.TradingDate(cycle.Now));
    }

    private async Task ApplyStopsAsync(Cycle cycle, CancellationToken cancellationToken)
    {
        foreach (var position in cycle.Positions.ToList())
        {
            if (await FreshQuoteAsync(cycle, position.ContractSymbol, cancellationToken) is not { } quote)
            {
                continue;
            }

            if (position.IsStopHit(quote.Bid, quote.Ask))
            {
                await CloseAsync(cycle, position, quote, "stop", cancellationToken);
            }
            else if (position.IsTargetHit(quote.Bid, quote.Ask))
            {
                await CloseAsync(cycle, position, quote, "alvo", cancellationToken);
            }
        }
    }

    private async Task ApplyDayTradeCloseAsync(Cycle cycle, CancellationToken cancellationToken)
    {
        if (B3Calendar.LocalTime(cycle.Now) < paperOptions.Value.DayTradeFlattenAt)
        {
            return;
        }

        var dayTrade = cycle.Assignments.Where(a => a.FlattenAtDayEnd).Select(a => a.Id).ToHashSet();
        foreach (var position in cycle.Positions.Where(p => p.AssignmentId is { } id && dayTrade.Contains(id)).ToList())
        {
            if (cycle.Quotes.TryGetValue(position.ContractSymbol, out var quote))
            {
                await CloseAsync(cycle, position, quote, "fim do pregão", cancellationToken);
            }
        }
    }

    private async Task EvaluateAssignmentAsync(Cycle cycle, StrategyAssignment assignment, CancellationToken cancellationToken)
    {
        if (!cycle.Assets.TryGetValue(assignment.Symbol, out var asset))
        {
            cycle.Messages.Add($"{assignment.Symbol}: ativo não cadastrado.");
            return;
        }

        var options = paperOptions.Value;
        var instrument = InstrumentSpec.For(asset);
        var contract = await feed.ResolveSymbolAsync(asset, cancellationToken);
        var spec = await ContractSpecAsync(cycle, contract, instrument, cancellationToken);
        if (cycle.State.IsHalted && spec is null && cycle.Mode.SendsToBroker())
        {
            // Especificação divergente travou o robô neste ciclo: não avalia mais nada deste ativo.
            return;
        }

        var candles = await feed.GetBarsAsync(asset, contract, assignment.Timeframe, options.BarsToLoad, cancellationToken);

        // Decide-se só com barras fechadas, como no backtest: a barra só conta depois que o horário de fim dela passou.
        // Com o mercado fechado, a última barra do pregão já está completa e entra normalmente.
        var barLength = TimeSpan.FromMinutes((int)assignment.Timeframe);
        var closed = candles.Where(c => c.OpenTime + barLength <= cycle.Now).OrderBy(c => c.OpenTime).ToList();
        if (closed.Count == 0)
        {
            return;
        }

        if (!assignment.MarkProcessed(closed[^1].OpenTime))
        {
            // Entre uma barra e outra, só o stop de entrada armado pode agir.
            if (assignment.ArmedDirection is not null)
            {
                await TriggerArmedEntryAsync(cycle, assignment, asset, instrument, contract, closed, cancellationToken);
            }

            return;
        }

        // Barra nova: o stop de entrada da barra anterior expira; a estratégia decide de novo.
        assignment.Disarm();

        var strategy = assignment.CreateStrategy();
        var bars = Bar.FromCandles(closed);
        if (bars.Count < strategy.WarmupBars)
        {
            cycle.Messages.Add($"{assignment.Symbol}: histórico insuficiente ({bars.Count} de {strategy.WarmupBars} barras).");
            return;
        }

        var history = new History(bars, bars.Count - 1);
        var position = cycle.Positions.FirstOrDefault(p => p.AssignmentId == assignment.Id);
        var context = position is null ? PositionContext.None : new PositionContext(position.Direction, position.EntryPrice, position.BarsHeld);
        var signal = strategy.Evaluate(history, context);
        var target = signal.Target == PositionDirection.Short && !instrument.AllowShort ? PositionDirection.Flat : signal.Target;
        cycle.Messages.Add($"{assignment.Symbol} → {contract}: barra {DescribeBar(closed[^1], assignment.Timeframe)} avaliada, sinal: {Describe(target)}.");
        var decision = new TradingDecision(cycle.Now, cycle.Mode, assignment.Id, assignment.Symbol, contract, assignment.StrategyKey, closed[^1].OpenTime, target);
        decision.SetContext(assignment.Parameters, FeatureExtractor.TryExtract(history, target)?.Values, CodeVersion.Current);
        cycle.Decisions.Add(decision);

        if (position is not null)
        {
            position.CountBar();

            // A excursão da barra que acabou de fechar, como no backtest — e só de barra que começou depois
            // da entrada: contar a máxima de antes faria o acompanhamento ativar por um movimento que a
            // posição não viveu.
            if (closed[^1].OpenTime >= position.EntryTime)
            {
                position.TrackBar(bars[^1].High, bars[^1].Low);
            }

            if (target == position.Direction)
            {
                // Duas fontes podem apertar o stop na mesma barra: a estratégia e a política de proteção.
                // As duas mexem só no livro aqui, e a corretora recebe UMA alteração com o nível final —
                // cada envio é uma requisição, e mandar dois seria gastar cota para chegar ao mesmo lugar.
                var installed = position.Stop;
                var reasons = new List<string>();

                // O stop vai arredondado para o tick: fora do tick a corretora recusa a alteração e o livro
                // do robô passaria a acreditar numa proteção mais apertada do que a registrada lá.
                if (signal.StopPrice is { } candidate && position.TightenStop(instrument.RoundToTick(candidate)))
                {
                    reasons.Add($"estratégia {assignment.StrategyKey}");
                }

                // Folga mínima do stop: o maior entre o spread e a distância que a corretora exige. O
                // spread porque numa venda o stop dispara no ask (no WIN, 5 pontos); a distância da
                // corretora porque dentro dela a alteração é recusada. A cotação já veio do cache do
                // ciclo (ApplyStopsAsync a buscou).
                var spread = cycle.Quotes.TryGetValue(position.ContractSymbol, out var cached) && cached.Ask > cached.Bid
                    ? cached.Ask - cached.Bid
                    : 0m;
                reasons.Add(ApplyProtection(position, instrument, history, Math.Max(spread, spec?.MinStopDistance ?? 0m)));
                await FlushStopAsync(cycle, position, installed, string.Join("; ", reasons), cancellationToken);
                decision.Conclude(DecisionOutcome.Held,
                    $"Mantém a posição {Describe(position.Direction)} de {position.Quantity}; stop {position.Stop?.ToString("N2", PtBr) ?? "—"} ({string.Join("; ", reasons)}).");
                return;
            }
        }
        else if (target == PositionDirection.Flat)
        {
            return;
        }

        var quote = await FreshQuoteAsync(cycle, contract, cancellationToken);
        if (quote is null)
        {
            cycle.Messages.Add($"{contract}: sem cotação recente (mercado fechado?).");
            decision.Conclude(DecisionOutcome.Blocked, "Sem cotação recente (mercado fechado?).");
            return;
        }

        if (position is not null)
        {
            if (!await CloseAsync(cycle, position, quote, "sinal", cancellationToken))
            {
                decision.Conclude(DecisionOutcome.Failed, $"A corretora não executou o encerramento da posição {Describe(position.Direction)}.");
                return;
            }

            decision.Conclude(DecisionOutcome.Exited, $"Encerrou a posição {Describe(position.Direction)}: o sinal mudou para {Describe(target)}.");
        }

        if (target == PositionDirection.Flat)
        {
            return;
        }

        if (signal.EntryStop is { } level)
        {
            // Stop de entrada: não entra agora; arma até o fim da barra seguinte (mesma regra do backtest).
            var rounded = instrument.RoundToTick(level);
            assignment.Arm(target, rounded, signal.StopPrice, signal.TargetPrice, closed[^1].OpenTime + (barLength * 2));
            cycle.Messages.Add($"{contract}: stop de entrada armado em {rounded:N2} ({Describe(target)}), válido até o fim da próxima barra.");
            decision.Conclude(DecisionOutcome.Armed, $"Stop de entrada armado: {Describe(target)} se o preço cruzar {rounded:N2} até o fim da próxima barra.");
            return;
        }

        await TryOpenAsync(cycle, assignment, asset, instrument, contract, quote, history, signal, target, decision, cancellationToken);
    }

    /// <summary>
    /// Dispara o stop de entrada armado se a cotação cruzou o nível (compra no ask acima, venda no bid abaixo).
    /// A entrada passa por todas as checagens de sempre: travas, horário, IA, tamanho e gestor de risco.
    /// </summary>
    private async Task TriggerArmedEntryAsync(
        Cycle cycle,
        StrategyAssignment assignment,
        Asset asset,
        InstrumentSpec instrument,
        string contract,
        IReadOnlyList<Candle> closed,
        CancellationToken cancellationToken)
    {
        var direction = assignment.ArmedDirection!.Value;
        var level = assignment.ArmedLevel!.Value;
        if (cycle.Now > assignment.ArmedUntil || cycle.Positions.Any(p => p.AssignmentId == assignment.Id))
        {
            if (cycle.Now > assignment.ArmedUntil)
            {
                cycle.Messages.Add($"{contract}: stop de entrada em {level:N2} expirou sem ser tocado.");
            }

            assignment.Disarm();
            return;
        }

        if (await FreshQuoteAsync(cycle, contract, cancellationToken) is not { } quote)
        {
            return;
        }

        var crossed = direction == PositionDirection.Long ? quote.Ask >= level : quote.Bid <= level;
        if (!crossed)
        {
            return;
        }

        var bars = Bar.FromCandles(closed);
        var history = new History(bars, bars.Count - 1);
        var signal = new StrategySignal(direction, assignment.ArmedStop, assignment.ArmedTarget, level);
        var decision = new TradingDecision(cycle.Now, cycle.Mode, assignment.Id, assignment.Symbol, contract, assignment.StrategyKey, closed[^1].OpenTime, direction);
        decision.SetContext(assignment.Parameters, FeatureExtractor.TryExtract(history, direction)?.Values, CodeVersion.Current);
        cycle.Decisions.Add(decision);
        cycle.Messages.Add($"{contract}: preço cruzou o stop de entrada {level:N2}.");
        assignment.Disarm();
        await TryOpenAsync(cycle, assignment, asset, instrument, contract, quote, history, signal, direction, decision, cancellationToken);
    }

    private async Task TryOpenAsync(
        Cycle cycle,
        StrategyAssignment assignment,
        Asset asset,
        InstrumentSpec instrument,
        string contract,
        Quote quote,
        History history,
        StrategySignal signal,
        PositionDirection target,
        TradingDecision decision,
        CancellationToken cancellationToken)
    {
        var options = paperOptions.Value;
        var localTime = B3Calendar.LocalTime(cycle.Now);
        var blocked = cycle.State.IsHalted ? $"robô travado ({cycle.State.HaltReason})"
            : RiskManager.FindGlobalBreach(cycle.Account.Snapshot(cycle.Positions), cycle.Limits) is { } breach ? breach
            : localTime < options.NoEntriesBefore || localTime > options.NoEntriesAfter ? "fora do horário de entradas"
            : assignment.FlattenAtDayEnd && localTime >= options.DayTradeFlattenAt ? "day trade após o horário de encerramento"
            : cycle.Mode.SendsToBroker() && cycle.Positions.Any(p => p.ContractSymbol == contract)
                ? "já existe posição do robô neste contrato (a corretora soma posições do mesmo ativo)"
            : null;
        if (blocked is not null)
        {
            cycle.Messages.Add($"{contract}: entrada bloqueada, {blocked}.");
            decision.Conclude(DecisionOutcome.Blocked, $"Entrada bloqueada: {blocked}.");
            return;
        }

        var features = FeatureExtractor.TryExtract(history, target);
        double? probability = null;
        // O modelo só conhece variáveis diárias; alocações antigas intradiárias com IA ligada não usam o filtro.
        if (assignment.UseMetaModel && assignment.Timeframe != Timeframe.D1)
        {
            cycle.Messages.Add($"{contract}: filtro da IA ignorado, o modelo é treinado em barras diárias e a alocação usa {assignment.Timeframe}.");
        }
        else if (assignment.UseMetaModel && features is not null
            && await learning.GetActiveFilterAsync(assignment.StrategyKey, cancellationToken) is { } active)
        {
            var assessment = active.Filter.Assess(features);
            probability = assessment.Probability;
            decision.SetProbability(assessment.Probability);
            decision.SetModel(active.Model.Id);
            if (!assessment.Allowed)
            {
                cycle.Messages.Add($"{contract}: a IA vetou a entrada (chance estimada {assessment.Probability:P0}).");
                decision.Conclude(DecisionOutcome.Vetoed, $"A IA vetou: chance estimada de acerto {assessment.Probability:P0}, abaixo do limiar do modelo.");
                return;
            }
        }

        var isBuy = target == PositionDirection.Long;
        var price = quote.PriceFor(isBuy);
        decimal? stopDistance = signal.StopPrice is { } signalStop ? Math.Abs((signal.EntryStop ?? history.Current.Close) - signalStop) : null;
        var equity = cycle.Account.Equity(cycle.Positions);
        if (cycle.Mode.SendsToBroker())
        {
            // Na corretora o tamanho segue o saldo real da conta: usa o menor entre o livro do robô e o patrimônio
            // de agora no MT5 (que muda com depósitos, saques ou operações manuais).
            if (await BrokerEquityAsync(cycle, cancellationToken) is not { } brokerEquity)
            {
                cycle.Messages.Add($"{contract}: patrimônio da conta indisponível no MT5; entrada adiada.");
                decision.Conclude(DecisionOutcome.Blocked, "Patrimônio da conta indisponível no MT5: sem ele não há como dimensionar a posição.");
                return;
            }

            equity = Math.Min(equity, brokerEquity);
        }

        var equityNote = cycle.Mode.SendsToBroker()
            ? $"patrimônio usado {equity.ToString("C0", PtBr)} (menor entre o livro do robô e o saldo da conta no MT5); "
            : string.Empty;

        var otherContracts = cycle.Positions.Where(p => p.IsFuture).Sum(p => p.Quantity);
        var sizing = PositionSizer.Explain(price, stopDistance, equity, options.RiskPerTradePercent, instrument, cycle.Limits, otherContracts,
            backtestOptions.Value.Costs(), holdsOvernight: !assignment.FlattenAtDayEnd);
        var quantity = sizing.Quantity;
        decision.SetSizing(equityNote + sizing.Explanation);
        if (quantity <= 0)
        {
            cycle.Messages.Add($"{contract}: tamanho calculado menor que um lote.");
            decision.Conclude(DecisionOutcome.Blocked, "Tamanho calculado menor que um lote.");
            return;
        }

        var side = isBuy ? OrderSide.Buy : OrderSide.Sell;

        // A perda até o stop vai junto com a ordem: é dela que o teto de risco agregado faz a conta de quanto
        // já está em jogo nas outras posições. Sem stop, o risco não é medível e o gestor de risco decide.
        var riskAtStop = stopDistance is > 0 ? stopDistance.Value * quantity * instrument.Multiplier : (decimal?)null;
        var order = new OrderRequest(asset.Symbol, asset.AssetClass, side, quantity, price * instrument.Multiplier, riskAtStop);
        var riskDecision = RiskManager.Evaluate(order, cycle.Account.Snapshot(cycle.Positions), cycle.Limits, cycle.State);
        if (!riskDecision.IsApproved)
        {
            cycle.Messages.Add($"{contract}: entrada rejeitada pelo risco: {string.Join(" ", riskDecision.Violations)}");
            decision.Conclude(DecisionOutcome.Rejected, $"Recusada pelo gestor de risco: {string.Join(" ", riskDecision.Violations)}");
            return;
        }

        // A corretora recusa stop mais perto do preço do que a distância mínima dela. Recusar aqui, com o
        // motivo, é melhor que mandar e levar recusa — ou pior, a ordem executar e o stop não ficar.
        // A especificação já está no cache do ciclo: quem avaliou a alocação a leu e conferiu.
        var spec = await ContractSpecAsync(cycle, contract, instrument, cancellationToken);
        if (spec?.MinStopDistance is > 0 && stopDistance is { } planned && planned < spec.MinStopDistance)
        {
            var reason = $"stop de {planned.ToString("N2", PtBr)} está dentro da distância mínima de "
                + $"{spec.MinStopDistance.ToString("N2", PtBr)} que a corretora exige.";
            cycle.Messages.Add($"{contract}: entrada recusada, {reason}");
            decision.Conclude(DecisionOutcome.Blocked, $"Entrada recusada: {reason}");
            return;
        }

        if (spec?.MarginInitial is > 0 && cycle.Mode.SendsToBroker()
            && await cycle.Executor.GetFreeMarginAsync(cancellationToken) is { } freeMargin)
        {
            var required = spec.MarginInitial * quantity;
            if (required > freeMargin)
            {
                var reason = $"garantia de {required.ToString("C2", PtBr)} para {quantity} contrato(s) não cabe "
                    + $"na margem livre de {freeMargin.ToString("C2", PtBr)}.";
                cycle.Messages.Add($"{contract}: entrada recusada, {reason}");
                decision.Conclude(DecisionOutcome.Blocked, $"Entrada recusada: {reason}");
                return;
            }
        }

        decimal? stop = stopDistance is > 0 ? instrument.RoundToTick(price - ((int)target * stopDistance.Value)) : null;
        decimal? takeProfit = signal.TargetPrice is { } signalTarget
            ? instrument.RoundToTick(price + ((int)target * Math.Abs(signalTarget - (signal.EntryStop ?? history.Current.Close))))
            : null;
        var instruction = new OrderInstruction(contract, side, quantity, price, stop, null, NewClientId("e"), $"entrada {assignment.StrategyKey}", takeProfit);
        decision.SetOrder(instruction.ClientOrderId);
        var (result, intent) = await SendWithIntentAsync(cycle, instruction, OrderPurpose.Entry, assignment.Id, null, assignment.StrategyKey, cancellationToken);
        if (!result.Filled || result.Quantity <= 0)
        {
            cycle.Messages.Add($"{contract}: ordem de entrada não executada: {result.Message}");
            decision.Conclude(DecisionOutcome.Failed, $"Ordem de entrada não executada: {result.Message}");
            return;
        }

        // O diário só leva as variáveis de entradas em barras diárias: é com elas que a IA é treinada.
        var journalFeatures = assignment.Timeframe == Timeframe.D1 ? features : null;
        var (position, fill) = cycle.Account.OpenPosition(assignment.Id, instrument, contract, assignment.StrategyKey, target, result.Quantity,
            result.Price, stop, backtestOptions.Value.Costs(), journalFeatures, probability, cycle.Now, result.BrokerTicket, takeProfit);
        paper.AddPosition(position);
        paper.AddFill(fill);
        intent.LinkPosition(position.Id);
        cycle.Positions.Add(position);
        cycle.Opened++;
        cycle.Messages.Add($"{contract}: {(isBuy ? "compra" : "venda")} de {result.Quantity} a {fill.Price}.");
        decision.SetExecution(result.Quantity, fill.Price, stop);
        decision.Conclude(DecisionOutcome.Entered, $"{(isBuy ? "Comprou" : "Vendeu")} {result.Quantity} a {fill.Price:N2}" + (stop is { } s ? $", stop {s:N2}." : ", sem stop."));
    }

    /// <summary>
    /// Sobe o stop da posição aberta pela política de proteção, com a MESMA regra e os mesmos parâmetros do
    /// backtest: empate em N R e stop que acompanha o extremo favorável.
    ///
    /// <para>Decide na barra fechada, com o fechamento dela como preço, exatamente como o backtest — se aqui
    /// o gatilho fosse a cotação de cada ciclo, a mesma regra daria resultados diferentes nos dois lugares e
    /// o backtest pararia de valer como evidência.</para>
    /// </summary>
    /// <returns>Texto curto para o extrato da decisão: o que a política fez, ou por que não fez nada.</returns>
    private string ApplyProtection(PaperPosition position, InstrumentSpec instrument, History history, decimal spread)
    {
        var settings = backtestOptions.Value.Protection.ToDomain();
        if (!settings.IsEnabled)
        {
            return ProtectionPolicy.ReasonDisabled;
        }

        var atr = settings.Mode == TrailMode.Atr && history.Has(settings.AtrPeriod + 1)
            ? Indicators.Atr(history, settings.AtrPeriod)
            : (decimal?)null;
        var price = history.Current.Close;
        var context = new ProtectionContext(
            position.Direction,
            position.EntryPrice,
            position.Stop,
            position.RiskPerUnit,
            position.ExtremePrice,
            price,
            instrument.TickSize,
            atr,
            backtestOptions.Value.Costs().BreakevenCushion(price, instrument.Multiplier, instrument.TickSize, instrument.IsFuture),
            spread);

        var adjustment = ProtectionPolicy.Next(context, settings);
        if (adjustment.Stop is not { } stop || !position.TightenStop(stop, settings.Version))
        {
            return adjustment.Reason;
        }

        return $"{adjustment.Reason} para {stop.ToString("N2", PtBr)}";
    }

    /// <summary>
    /// Manda para a corretora o stop que o livro passou a ter, se ele mudou, e registra a alteração na
    /// auditoria com o motivo.
    ///
    /// <para>Quando a corretora recusa, o livro fica com o stop apertado e a conciliação do próximo ciclo
    /// tenta instalar de novo — a proteção que já estava lá não é removida em nenhum momento.</para>
    /// </summary>
    private async Task FlushStopAsync(
        Cycle cycle,
        PaperPosition position,
        decimal? installed,
        string reason,
        CancellationToken cancellationToken)
    {
        if (position.Stop is not { } stop || stop == installed)
        {
            return;
        }

        var accepted = position.BrokerTicket is not { } ticket
            || await cycle.Executor.UpdateStopAsync(position.ContractSymbol, ticket, stop, cancellationToken);
        if (!accepted)
        {
            cycle.Messages.Add($"{position.ContractSymbol}: a corretora não aceitou o novo stop {stop.ToString("N2", PtBr)}; o robô segue vigiando o stop.");
        }

        audit.Record(new AuditEntry(
            "stop.movido",
            Actor,
            $"{position.ContractSymbol}: stop de {installed?.ToString("N2", PtBr) ?? "sem stop"} para {stop.ToString("N2", PtBr)} ({reason})"
                + (accepted ? string.Empty : " — recusado pela corretora"),
            cycle.Now));
    }

    /// <returns>Falso se a corretora não executou: a posição continua aberta e o robô é travado.</returns>
    private async Task<bool> CloseAsync(Cycle cycle, PaperPosition position, Quote quote, string reason, CancellationToken cancellationToken)
    {
        var side = position.Direction == PositionDirection.Long ? OrderSide.Sell : OrderSide.Buy;
        var instruction = new OrderInstruction(position.ContractSymbol, side, position.Quantity, quote.PriceFor(side == OrderSide.Buy),
            null, position.BrokerTicket, NewClientId("s"), reason);
        var (result, _) = await SendWithIntentAsync(cycle, instruction, OrderPurpose.Exit, position.AssignmentId, position.Id, position.StrategyKey, cancellationToken);
        if (!result.Filled)
        {
            Halt(cycle, $"Falha ao encerrar {position.ContractSymbol} ({reason}): {result.Message} A posição continua aberta.");
            return false;
        }

        RecordClose(cycle, position, result.Price, reason);
        return true;
    }

    private void RecordClose(Cycle cycle, PaperPosition position, decimal price, string reason)
    {
        var (fill, entry) = cycle.Account.ClosePosition(position, price, backtestOptions.Value.Costs(), reason, cycle.Now);
        paper.AddFill(fill);
        paper.RemovePosition(position);
        journal.Add(entry);
        cycle.Positions.Remove(position);
        cycle.Closed++;
        cycle.Messages.Add($"{position.ContractSymbol}: encerrada ({reason}), resultado {fill.RealizedProfit:C}.");
    }

    /// <summary>Trava o robô (bloqueia entradas; saídas continuam). Destravar é sempre humano.</summary>
    private void Halt(Cycle cycle, string reason)
    {
        cycle.Messages.Add($"ROBÔ TRAVADO: {reason}");
        if (!cycle.State.IsHalted)
        {
            cycle.State.Halt(reason, Actor, cycle.Now);
            audit.Record(new AuditEntry("kill-switch.halt", Actor, reason, cycle.Now));
        }
    }

    private void AuditOrder(Cycle cycle, OrderInstruction instruction, OrderResult result)
    {
        if (!cycle.Mode.SendsToBroker())
        {
            return;
        }

        audit.Record(new AuditEntry(result.Filled ? "ordem.executada" : "ordem.recusada", Actor,
            $"[{cycle.Mode.Describe()}] {instruction.Side} {instruction.Quantity} {instruction.Symbol} ({instruction.Reason}) " +
            $"stop={instruction.StopLoss} id={instruction.ClientOrderId}: {result.Message} preço={result.Price} ticket={result.BrokerTicket}",
            cycle.Now));
    }

    /// <summary>Grava a intenção ANTES de enviar (para sobreviver a uma queda no meio), envia e registra o resultado.</summary>
    private async Task<(OrderResult Result, OrderIntent Intent)> SendWithIntentAsync(
        Cycle cycle,
        OrderInstruction instruction,
        OrderPurpose purpose,
        Guid? assignmentId,
        Guid? positionId,
        string strategyKey,
        CancellationToken cancellationToken)
    {
        var intent = new OrderIntent(cycle.Mode, instruction.ClientOrderId, purpose, instruction.Symbol, instruction.Side, instruction.Quantity,
            instruction.ReferencePrice, instruction.StopLoss, assignmentId, positionId, strategyKey, instruction.Reason, clock.GetUtcNow());
        intents.Add(intent);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var result = await cycle.Executor.SendAsync(instruction, cancellationToken);
        intent.Complete(result.Filled, result.Price, result.Quantity, result.BrokerTicket, result.Message, clock.GetUtcNow());
        AuditOrder(cycle, instruction, result);

        // Stop que não ficou na corretora: a posição só está protegida pelo stop do robô, que depende do PC ligado.
        // Trava novas entradas (saídas e o stop por software continuam) até alguém conferir no MT5.
        if (result.Filled && instruction.StopLoss is not null && result.StopConfirmed == false)
        {
            Halt(cycle, $"o stop de {instruction.Symbol} não ficou registrado na corretora; confira no MT5 antes de destravar.");
        }

        return (result, intent);
    }

    private static readonly System.Globalization.CultureInfo PtBr = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>
    /// Lê a especificação do contrato na corretora, uma vez por ciclo, e confere contra a que o robô supõe.
    /// Divergência TRAVA o robô.
    ///
    /// <para>Até 15/11/2026 ninguém conferia isto: <see cref="InstrumentSpec"/> guarda tick e valor do
    /// ponto em tabela fixa no código, e o conector lia <c>symbol_info</c> só para o modo de preenchimento.
    /// Se a B3 mudasse a especificação, ou se o contrato resolvido não fosse o esperado, o dimensionamento
    /// e o arredondamento do stop ficariam errados <b>em silêncio</b> — e errado em silêncio é pior que
    /// recusado com motivo.</para>
    ///
    /// <para>Conector que não sabe responder (simulação interna) não trava nada: devolve nulo, e a folga do
    /// stop volta a ser o spread. Campo que a corretora não informou também não trava — não se exige
    /// conferência de número que não existe.</para>
    /// </summary>
    private async Task<BrokerContractSpec?> ContractSpecAsync(
        Cycle cycle,
        string contract,
        InstrumentSpec instrument,
        CancellationToken cancellationToken)
    {
        if (cycle.Specs.TryGetValue(contract, out var cached))
        {
            return cached;
        }

        BrokerContractSpec? spec = null;
        try
        {
            spec = await feed.GetSymbolSpecAsync(contract, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            cycle.Messages.Add($"{contract}: especificação do contrato indisponível no conector ({ex.Message}).");
        }

        cycle.Specs[contract] = spec;
        if (spec is null)
        {
            return null;
        }

        if (ContractSpecCheck.FindDivergence(instrument, spec) is { } divergence)
        {
            Halt(cycle, divergence + " Confira o contrato e o cadastro do ativo antes de liberar.");
            audit.Record(new AuditEntry("contrato.divergente", Actor, divergence, cycle.Now));
            cycle.Specs[contract] = null;
            return null;
        }

        if (ContractSpecCheck.IsIncomplete(spec))
        {
            cycle.Messages.Add($"{contract}: a corretora não informou tick ou valor do tick; "
                + "a especificação do robô não pôde ser conferida neste ciclo.");
        }

        return spec;
    }

    private static async Task<decimal?> BrokerEquityAsync(Cycle cycle, CancellationToken cancellationToken)
    {
        if (!cycle.BrokerEquityLoaded)
        {
            cycle.BrokerEquityLoaded = true;
            try
            {
                cycle.BrokerEquity = await cycle.Executor.GetEquityAsync(cancellationToken) is > 0 and var value ? value : null;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                cycle.BrokerEquity = null;
            }
        }

        return cycle.BrokerEquity;
    }

    private static string NewClientId(string kind) => $"{kind}-{Guid.NewGuid():N}";

    private async Task<Quote?> FreshQuoteAsync(Cycle cycle, string symbol, CancellationToken cancellationToken)
    {
        if (!cycle.Quotes.TryGetValue(symbol, out var quote))
        {
            try
            {
                quote = await feed.GetQuoteAsync(symbol, cancellationToken);
                cycle.Quotes[symbol] = quote;
            }
            catch (HttpRequestException ex)
            {
                cycle.Messages.Add($"{symbol}: cotação indisponível ({ex.Message}).");
                return null;
            }
        }

        return quote.IsFresh(cycle.Now, TimeSpan.FromSeconds(paperOptions.Value.MaxQuoteAgeSeconds)) ? quote : null;
    }

    private static string DescribeBar(Candle candle, Timeframe timeframe) =>
        timeframe == Timeframe.D1
            ? $"de {DateOnly.FromDateTime(candle.OpenTime.UtcDateTime):dd/MM}"
            : $"das {B3Calendar.ToLocal(candle.OpenTime):dd/MM HH:mm}";

    private static string Describe(PositionDirection direction) => direction switch
    {
        PositionDirection.Long => "comprado",
        PositionDirection.Short => "vendido",
        _ => "fora do mercado",
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Operação ({Mode}): {Message}")]
    private partial void LogMessage(string mode, string message);

    private sealed class Cycle(
        DateTimeOffset now,
        ExecutionMode mode,
        IOrderExecutor executor,
        PaperAccount account,
        List<PaperPosition> positions,
        IReadOnlyList<StrategyAssignment> assignments,
        Dictionary<string, Asset> assets,
        TradingState state,
        RiskLimits limits)
    {
        public DateTimeOffset Now { get; } = now;

        /// <summary>Patrimônio da conta no MT5, lido uma vez por ciclo.</summary>
        public decimal? BrokerEquity { get; set; }

        public bool BrokerEquityLoaded { get; set; }

        public ExecutionMode Mode { get; } = mode;

        public IOrderExecutor Executor { get; } = executor;

        public PaperAccount Account { get; } = account;

        public List<PaperPosition> Positions { get; } = positions;

        public IReadOnlyList<StrategyAssignment> Assignments { get; } = assignments;

        public Dictionary<string, Asset> Assets { get; } = assets;

        public TradingState State { get; } = state;

        public RiskLimits Limits { get; } = limits;

        public Dictionary<string, Quote> Quotes { get; } = [];

        /// <summary>Especificação de cada contrato, lida uma vez por ciclo. Ausente = conector não respondeu.</summary>
        public Dictionary<string, BrokerContractSpec?> Specs { get; } = [];

        public List<string> Messages { get; } = [];

        public List<TradingDecision> Decisions { get; } = [];

        public int Opened { get; set; }

        public int Closed { get; set; }
    }
}

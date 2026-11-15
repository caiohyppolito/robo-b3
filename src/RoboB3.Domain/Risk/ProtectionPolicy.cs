using RoboB3.Domain.Backtesting;
using RoboB3.Domain.Strategies;

namespace RoboB3.Domain.Risk;

/// <summary>Resultado de uma consulta à política. <see cref="Stop"/> vazio significa "não mexer".</summary>
public sealed record StopAdjustment(decimal? Stop, string Reason)
{
    public bool Moves => Stop is not null;

    public static StopAdjustment Keep(string reason) => new(null, reason);
}

/// <summary>Tudo o que a política precisa saber da posição para decidir o próximo stop.</summary>
/// <param name="Direction">Comprada ou vendida.</param>
/// <param name="EntryPrice">Preço de entrada efetivo (o que a corretora deu, não o que se pediu).</param>
/// <param name="CurrentStop">Stop que está valendo agora; nulo quando a posição não tem stop.</param>
/// <param name="RiskPerUnit">R: distância entre a entrada efetiva e o stop inicial aceito. Zero quando não houve stop.</param>
/// <param name="ExtremePrice">Melhor preço visto desde a entrada (máxima, se comprado; mínima, se vendido).</param>
/// <param name="MarketPrice">Último preço conhecido.</param>
/// <param name="TickSize">Variação mínima de preço do ativo.</param>
/// <param name="Atr">ATR do período configurado, quando houver. Sem ele, o modo por ATR não inventa distância.</param>
/// <param name="CostPerUnit">Custo de ida e volta por unidade, em preço, para o empate não ser prejuízo.</param>
/// <param name="MinClearance">
/// Folga mínima entre o preço e o stop. Zero usa um tick.
///
/// <para>Um tick não basta porque <see cref="MarketPrice"/> é o último negócio e o stop não executa nele:
/// numa compra ele executa no bid, numa venda no ask. Com o spread do WIN em 5 pontos, um stop de venda a
/// um tick acima do último preço já está dentro do spread e sai na hora. Quem chama passa o spread (ou a
/// distância mínima que a corretora exige, quando ela estiver disponível).</para>
/// </param>
public sealed record ProtectionContext(
    PositionDirection Direction,
    decimal EntryPrice,
    decimal? CurrentStop,
    decimal RiskPerUnit,
    decimal ExtremePrice,
    decimal MarketPrice,
    decimal TickSize,
    decimal? Atr = null,
    decimal CostPerUnit = 0m,
    decimal MinClearance = 0m);

/// <summary>Como o stop da corretora e o stop do livro divergiram.</summary>
public enum StopDivergence
{
    /// <summary>Iguais, ou diferentes por menos de meio tick, que é ruído de arredondamento.</summary>
    None = 0,

    /// <summary>A corretora está com um stop MAIS protetivo que o registrado: o livro adota o dela.</summary>
    BrokerMoreProtective = 1,

    /// <summary>A corretora está com um stop MENOS protetivo: alguém afrouxou por fora. Reinstalar o do livro.</summary>
    BrokerLessProtective = 2,

    /// <summary>Não há stop na corretora: risco sem teto do lado onde o dinheiro está. Reinstalar.</summary>
    MissingAtBroker = 3,
}

/// <param name="Kind">Que tipo de divergência foi encontrada.</param>
/// <param name="BookStop">O stop que o livro do robô deve passar a considerar verdadeiro.</param>
/// <param name="NeedsReinstall">É preciso mandar o stop para a corretora de novo.</param>
/// <param name="Message">Explicação para o log e para a tela.</param>
public sealed record StopReconciliation(StopDivergence Kind, decimal? BookStop, bool NeedsReinstall, string Message);

/// <summary>
/// Proteção da posição aberta: o stop sobe junto com o lucro e nunca desce.
///
/// <para>Por que existe, e com que número: no copy-exness, 51 operações liquidadas entre 09/11 e 13/11/2026
/// deram acerto de 70,6% e profit factor de 1,17 — a perda média valia menos 1,00 R e o ganho médio só
/// mais 0,49 R, porque o alvo ficava em meio R. Não era o sinal que era ruim, era o alvo: cortava o ganho
/// pela metade e deixava a perda correr inteira. A correção não exige acertar mais, exige que o ganho médio
/// passe de 1 R — e é isso que o acompanhamento do stop faz, tirando o teto do ganho e subindo o piso da
/// perda.</para>
///
/// <para>A política é pura (sem I/O e sem relógio) por um motivo prático: cada regra pode ser conferida com
/// número na mão, que é a única forma de confiar nelas antes de haver dinheiro em cima.</para>
///
/// <para>Três invariantes que valem sempre:</para>
/// <list type="bullet">
/// <item><description><b>Catraca.</b> Um stop candidato pior que o atual é descartado, nunca aplicado. Nem
/// volatilidade crescente afrouxa proteção já instalada.</description></item>
/// <item><description><b>Passo mínimo.</b> Ganho menor que uma fração da distância não vira ordem: cada
/// alteração é uma requisição à corretora, e ajuste de centavo só gasta cota.</description></item>
/// <item><description><b>Arredondamento para fora.</b> O stop vai para o tick mais distante do preço. Para
/// o lado de dentro ele ficaria mais apertado do que a fórmula pediu, e aperto que ninguém pediu é posição
/// morrendo de ruído.</description></item>
/// </list>
/// </summary>
public static class ProtectionPolicy
{
    public const string ReasonDisabled = "proteção desligada";
    public const string ReasonFlat = "posição zerada";
    public const string ReasonWaiting = "aguardando ativação";
    public const string ReasonNoReference = "sem R e sem distância: não há referência para ativar";
    public const string ReasonNoAtr = "sem ATR: o modo por ATR não inventa distância";
    public const string ReasonNoImprovement = "sem melhoria sobre o stop atual";
    public const string ReasonShortStep = "ganho abaixo do passo mínimo";
    public const string ReasonTooClose = "stop candidato grudado no preço";
    public const string ReasonBreakeven = "empate";
    public const string ReasonTrailing = "acompanhamento";

    /// <summary>
    /// Distância que o stop mantém do extremo favorável, ou nulo quando ela não pode ser medida
    /// (modo desligado, ou modo por ATR sem ATR).
    /// </summary>
    public static decimal? TrailDistance(ProtectionSettings settings, decimal price, decimal? atr)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Mode switch
        {
            TrailMode.Atr => atr is > 0 ? atr.Value * settings.AtrMultiple : null,
            TrailMode.Percent => price > 0 ? price * settings.PercentOfPrice / 100m : null,
            _ => null,
        };
    }

    /// <summary>
    /// O próximo stop, ou a decisão de não mexer — com o motivo, sempre.
    ///
    /// <para>O extremo só anda a favor, então o stop candidato também só anda a favor. Na ativação o stop
    /// não é forçado para a entrada: com distância igual à do stop inicial e ativação em 1 R ele cai
    /// exatamente ali, mas por conta da fórmula. E entrada não é resultado zero — corretagem, taxas e
    /// slippage já foram pagos —, por isso o empate cobre os custos de ida e volta.</para>
    /// </summary>
    public static StopAdjustment Next(ProtectionContext context, ProtectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        var direction = (int)context.Direction;
        if (direction == 0)
        {
            return StopAdjustment.Keep(ReasonFlat);
        }

        if (!settings.IsEnabled)
        {
            return StopAdjustment.Keep(ReasonDisabled);
        }

        var distance = TrailDistance(settings, context.MarketPrice, context.Atr);

        // Sem stop inicial não há R. A distância de acompanhamento serve de referência no lugar dele: uma
        // posição sem stop ainda ganha proteção depois de andar uma distância a favor, em vez de ficar
        // descoberta para sempre.
        var reference = context.RiskPerUnit > 0 ? context.RiskPerUnit : distance ?? 0m;
        if (reference <= 0)
        {
            return StopAdjustment.Keep(settings.Mode == TrailMode.Atr ? ReasonNoAtr : ReasonNoReference);
        }

        var advance = (context.ExtremePrice - context.EntryPrice) * direction;
        decimal? candidate = null;
        var reason = ReasonWaiting;

        if (settings.BreakevenAtR is { } breakevenAtR && advance >= breakevenAtR * reference)
        {
            candidate = context.EntryPrice + (direction * (settings.CoverCostsAtBreakeven ? context.CostPerUnit : 0m));
            reason = ReasonBreakeven;
        }

        if (distance is { } trailDistance && advance >= settings.ActivateAtR * reference)
        {
            var trailed = context.ExtremePrice - (direction * trailDistance);
            if (candidate is null || (trailed - candidate.Value) * direction > 0)
            {
                candidate = trailed;
                reason = ReasonTrailing;
            }
        }

        if (candidate is null)
        {
            return StopAdjustment.Keep(settings.Mode == TrailMode.Atr && context.Atr is not > 0 ? ReasonNoAtr : ReasonWaiting);
        }

        var stop = InstrumentSpec.RoundToTickAwayFrom(candidate.Value, context.MarketPrice, context.TickSize);
        if (context.CurrentStop is { } current)
        {
            var gain = (stop - current) * direction;
            if (gain <= 0)
            {
                return StopAdjustment.Keep(ReasonNoImprovement);
            }

            if (gain < (distance ?? reference) * settings.MinStepFraction)
            {
                return StopAdjustment.Keep(ReasonShortStep);
            }
        }

        // Stop grudado no preço executaria na hora, e o que executa não é o último negócio: numa compra é
        // o bid, numa venda o ask. A proteção que já está instalada vale mais que uma saída imediata.
        var required = Math.Max(Math.Max(context.MinClearance, context.TickSize), 0m);
        var clearance = (context.MarketPrice - stop) * direction;
        if (clearance <= 0 || clearance < required)
        {
            return StopAdjustment.Keep(ReasonTooClose);
        }

        return new StopAdjustment(stop, reason);
    }

    /// <summary>
    /// Quanto esta posição ainda perde se o stop executar agora, na moeda da conta. Nunca negativo.
    ///
    /// <para>É esta parcela — o risco ATUAL, não o inicial — que o teto agregado consome. Conforme o stop
    /// sobe, a posição para de pesar no orçamento de risco, e com o stop acima da entrada ela pesa zero: o
    /// que está em jogo ali já é lucro travado. Medido pelo risco inicial, o teto bloquearia entrada nova
    /// por causa de posição que já não arrisca nada.</para>
    ///
    /// <para>Posição SEM stop tem dois casos, e misturá-los seria o erro:</para>
    /// <list type="bullet">
    /// <item><description>nunca teve stop (<paramref name="initialRiskPerUnit"/> zero) — é escolha de
    /// estratégia, como "comprar e segurar". Não ocupa este orçamento, que é de risco ATÉ O STOP; quem a
    /// contém são os limites de exposição por ativo, de contratos, de perda diária e de drawdown.</description></item>
    /// <item><description>tinha stop e está sem (<paramref name="initialRiskPerUnit"/> maior que zero) — é
    /// anomalia: a proteção sumiu. Devolve nulo, e o gestor de risco bloqueia entradas novas até haver stop.
    /// Risco que era medido e deixou de ser não vale zero.</description></item>
    /// </list>
    /// </summary>
    /// <param name="initialRiskPerUnit">R com que a posição nasceu: distância da entrada ao stop inicial.</param>
    public static decimal? OpenRisk(
        PositionDirection direction,
        decimal price,
        decimal? stop,
        int quantity,
        decimal multiplier,
        decimal initialRiskPerUnit)
    {
        if (direction == PositionDirection.Flat || quantity == 0)
        {
            return 0m;
        }

        if (stop is not { } level)
        {
            return initialRiskPerUnit > 0 ? null : 0m;
        }

        var adverse = (price - level) * (int)direction;
        return adverse <= 0 ? 0m : adverse * Math.Abs(quantity) * multiplier;
    }

    /// <summary>
    /// Compara o stop do livro com o que está instalado na corretora, e diz de qual dos dois a catraca deve
    /// contar a partir de agora.
    ///
    /// <para>Enquanto o robô é o único que mexe na posição os dois são o mesmo número. Quando alguém mexe
    /// por fora — mão no terminal, outra ferramenta, posição adotada depois de um reinício — eles divergem.
    /// Sem isto, a fórmula aprovaria como "melhora" um stop que na corretora é pior: a invariante valeria na
    /// nossa contabilidade, não onde o dinheiro está.</para>
    /// </summary>
    public static StopReconciliation Reconcile(PositionDirection direction, decimal? bookStop, decimal? brokerStop, decimal tickSize)
    {
        if (brokerStop is not { } broker || broker <= 0)
        {
            // Nenhum dos dois lados tem stop: é escolha de estratégia (comprar e segurar), não divergência.
            // Tratar como anomalia encheria o log de aviso a cada ciclo por uma posição que nasceu assim.
            return bookStop is null
                ? new StopReconciliation(StopDivergence.None, null, false, string.Empty)
                : new StopReconciliation(
                    StopDivergence.MissingAtBroker,
                    bookStop,
                    true,
                    "sem stop na corretora: a posição está protegida só pelo robô, que depende deste processo no ar");
        }

        if (bookStop is not { } book)
        {
            return new StopReconciliation(
                StopDivergence.BrokerMoreProtective,
                broker,
                false,
                $"a corretora tem stop em {broker} e o livro não tinha nenhum: o livro passa a contar do stop da corretora");
        }

        var difference = (broker - book) * (int)direction;
        if (Math.Abs(difference) < Math.Max(tickSize, 0m) / 2m)
        {
            return new StopReconciliation(StopDivergence.None, book, false, string.Empty);
        }

        return difference > 0
            ? new StopReconciliation(
                StopDivergence.BrokerMoreProtective,
                broker,
                false,
                $"stop da corretora ({broker}) está mais protetivo que o do livro ({book}): o livro passa a contar do da corretora")
            : new StopReconciliation(
                StopDivergence.BrokerLessProtective,
                book,
                true,
                $"stop da corretora ({broker}) está mais frouxo que o do livro ({book}): alguém mexeu por fora e o do livro será reinstalado");
    }
}

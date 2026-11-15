namespace RoboB3.Domain.Analysis;

/// <summary>
/// Monta barras de um tempo gráfico maior a partir das barras de um menor — M15 a partir de M5, por exemplo —
/// para que uma estratégia leia o contexto num tempo e o gatilho em outro sem precisar de duas séries.
///
/// <para><b>Só barras fechadas.</b> O intervalo a que a barra atual pertence está <b>em formação</b> e nunca
/// entra: a máxima, a mínima e o fechamento dele ainda vão mudar. O preço disso é o atraso — o regime pode
/// estar até um intervalo desatualizado —, e é o mesmo preço que o robô já paga em toda decisão, que só
/// acontece em barra fechada. A alternativa (usar o intervalo em formação) não enxerga o futuro, mas faz o
/// backtest ler um valor que o gráfico da corretora não mostrava naquele instante.</para>
///
/// <para><b>O intervalo mais antigo também não entra</b>, porque ele pode estar truncado pelo começo do
/// histórico disponível: entraria como uma barra com abertura e mínima erradas.</para>
///
/// <para><b>A janela é fixa de propósito.</b> Agregar tudo a cada barra custaria o histórico inteiro vezes
/// ele mesmo, e o <see cref="Indicators.Ema"/> e o <see cref="Indicators.Adx"/> já limitam a janela que
/// olham. Fixar o número de intervalos deixa o valor <b>determinístico</b>: a mesma barra devolve o mesmo
/// regime, independentemente de quanto histórico veio antes — o que importa para o backtest fora da amostra
/// dar o mesmo número do robô ao vivo.</para>
///
/// <para>Os intervalos são contados do relógio (00:00, 00:15, 00:30…) e <b>nunca atravessam o pregão</b>:
/// o primeiro intervalo do dia começa quando o pregão começa, como na corretora.</para>
/// </summary>
public static class HigherTimeframe
{
    /// <summary>
    /// Barras fechadas de <paramref name="minutes"/> minutos montadas a partir de <paramref name="history"/>,
    /// as mais recentes primeiro na construção e em ordem cronológica no resultado.
    ///
    /// <para>Devolve nulo quando não há o que montar: série sem hora (barras diárias) ou histórico curto.
    /// Nulo, e não uma série pela metade, porque uma estratégia que não sabe o regime tem de ficar de fora,
    /// não adivinhar.</para>
    /// </summary>
    /// <param name="minutes">Tamanho do intervalo. Precisa dividir 60 (5, 10, 15, 20, 30, 60).</param>
    /// <param name="bars">Quantos intervalos fechados montar, no máximo.</param>
    public static History? Closed(History history, int minutes, int bars)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minutes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bars);
        if (60 % minutes != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minutes), minutes, "O intervalo precisa dividir 60 para cair nas fronteiras do relógio.");
        }

        if (history.Current.Time is not { } now)
        {
            return null;
        }

        var currentDate = history.Current.Date;
        var currentBucket = BucketOf(now, minutes);
        var closed = new List<Bar>(bars);

        (DateOnly Date, int Bucket)? bucket = null;
        decimal open = 0, high = 0, low = 0, close = 0;
        long volume = 0;
        DateTimeOffset start = default;

        for (var i = 0; i < history.Count; i++)
        {
            var bar = history[i];
            if (bar.Time is not { } time)
            {
                break;
            }

            var key = (bar.Date, BucketOf(time, minutes));

            // O intervalo da barra atual ainda está sendo formado.
            if (key.Date == currentDate && key.Item2 == currentBucket)
            {
                continue;
            }

            if (bucket is null || bucket.Value != key)
            {
                if (bucket is not null)
                {
                    closed.Add(new Bar(bucket.Value.Date, open, high, low, close, volume) { Time = start });
                    if (closed.Count == bars)
                    {
                        return Chronological(closed);
                    }
                }

                bucket = key;
                close = bar.Close;
                high = bar.High;
                low = bar.Low;
                volume = 0;
            }

            // Caminhando para trás, cada barra mais antiga passa a ser a abertura e o início do intervalo.
            open = bar.Open;
            start = time;
            high = Math.Max(high, bar.High);
            low = Math.Min(low, bar.Low);
            volume += bar.Volume;
        }

        // O que sobrou acumulado é o intervalo mais antigo, possivelmente truncado: fica fora.
        return closed.Count > 0 ? Chronological(closed) : null;
    }

    private static History Chronological(List<Bar> newestFirst)
    {
        newestFirst.Reverse();
        return new History(newestFirst, newestFirst.Count - 1);
    }

    /// <summary>
    /// Em qual intervalo do relógio a barra cai, contado em minutos desde a época.
    ///
    /// <para>Não converte fuso de propósito. O fuso de Brasília está a um número <b>inteiro de horas</b> do
    /// UTC, e um intervalo que divide 60 cai nas mesmas fronteiras nos dois (09:15 em Brasília é 12:15 em
    /// UTC). Converter aqui custaria duas conversões de fuso por barra visitada — dezenas de milhões num
    /// backtest, e o gargalo da medição inteira. A equivalência com a conta por horário de Brasília é
    /// testada (<c>Os_intervalos_sao_os_mesmos_contados_pelo_horario_de_Brasilia</c>), porque a alternativa
    /// é confiar num raciocínio sobre fuso horário — e esses envelhecem mal.</para>
    /// </summary>
    private static int BucketOf(DateTimeOffset time, int minutes) =>
        (int)(time.ToUnixTimeSeconds() / 60 / minutes);
}

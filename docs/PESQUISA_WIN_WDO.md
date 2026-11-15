# WIN e WDO: diagnóstico da aplicação e pesquisa de projetos públicos

Feito em 15/11/2026. Complementa [referencias.md](referencias.md), que cobre a rodada de 07–08/11/2026 e
cujas conclusões **continuam valendo** — este documento não as repete, aponta para elas.

Os repositórios foram lidos em `C:\Workspace\Azure\Trade\Others`, clonados só para leitura:
**nenhum código externo foi executado, instalado ou copiado.** Ideias aproveitadas são
reimplementadas aqui, com a licença conferida antes.

---

## 1. Diagnóstico da aplicação

### O que ela é

| | |
|---|---|
| Backend | .NET 10, Clean Architecture: `Domain` (puro) ← `Application` ← `Infrastructure` ← `Api`/`Workers` |
| Banco | SQL Server, EF Core, migrações versionadas |
| Painel | React + TypeScript (`web/`) |
| Corretora | MetaTrader 5, via conector Python próprio (`mt5-gateway/`, FastAPI) |
| Ativos | WIN e WDO em M5 (90.000 barras cada, ago/2023–nov/2026); 49 ações/ETFs em D1 |
| Execução | três modos — Simulado, MT5 demo, MT5 real — trocados só por `ExecutionPolicy` |

### Sinais: de onde vêm e como entram

Oito estratégias em `RoboB3.Domain/Strategies/Strategies.cs`, todas olhando só o passado via
`History` (acessar barra futura **lança exceção** — garantia estrutural, não convenção).

| estratégia | tempo | entrada | stop inicial | alvo |
|---|---|---|---|---|
| `ema-vwap` | M5 | EMA rápida cruza SMA lenta, a favor da VWAP do dia, dentro da janela de horário | pontos fixos | pontos fixos |
| `level-breakout` | M5 | rompimento de nível (abertura, máx/mín de ontem, ou R1/S1), a favor da VWAP, com ADX mínimo | N × ATR | múltiplo do stop |
| `level-bounce` | M5 | toque no nível, esperando repique | % do preço | % do preço |
| `dunnigan-pullback` | M5 | 3+ barras de máximas e mínimas menores em tendência, **stop de entrada** acima da máxima | extremo da correção ± ATR | múltiplo de R |
| `sma-cross` | D1 | cruzamento de médias, com ADX opcional | N × ATR, recalculado a cada barra | — |
| `donchian-breakout` | D1 | rompimento de canal | N × ATR | — |
| `rsi-mean-reversion` | D1 | RSI baixo acima da média longa | 3 × ATR | — |
| `buy-and-hold` | D1 | referência | **nenhum** | — |

A IA (`RoboB3.Domain/Learning`) só pode **vetar entrada** (`ISignalFilter`); nunca cria operação nem
bloqueia saída, e só é promovida com o **piso do intervalo de confiança** acima do limiar.

### Gestão de ordens, posições e stops — o que está implementado

- **Dimensionamento** (`PositionSizer`): risco em % do patrimônio até o stop, já descontando slippage,
  taxas de ida e volta, corretagem fixa e **reserva de gap overnight** (p90 medido por segmento:
  futuro 0,61%, ETF 1,06%, ação 1,50%). Arredonda para baixo e **recusa** a entrada quando nem um lote
  cabe no risco — não força o mínimo.
- **Stop inicial**: definido pela estratégia, arredondado ao tick, enviado junto com a ordem de
  entrada. Se a corretora executa a ordem mas **não registra o stop**, o robô **trava**
  (`PaperTradingTests`: "não ficou registrado").
- **Stop que sobe** (`ProtectionPolicy`, novo em 15/11/2026): acompanhamento a 2 ATRs do extremo
  favorável a partir de 1 R, catraca que nunca afrouxa, passo mínimo de 1/8 da distância,
  arredondamento para o tick **mais distante** do preço, folga mínima pelo spread. **Vem desligado** —
  ver [PROTECAO_DA_POSICAO.md](PROTECAO_DA_POSICAO.md).
- **Conciliação do stop** com a corretora a cada ciclo: corretora mais protetiva é adotada pelo livro;
  corretora afrouxada por fora é reinstalada; divergência de volume **trava** o robô.
- **Alvo**: preço fixo enviado como TP; o robô também vigia internamente (`IsTargetHit`).
- **Encerramento de day trade** no horário, e `FlattenAtDayEnd` no backtest.
- **Sem retry automático** no cliente HTTP de ordens (ordem duplicada). Intenção de ordem gravada
  **antes** do envio (`OrderIntent`), com `ClientOrderId` único; o que ficou sem resposta é resolvido
  pela conciliação do ciclo seguinte, nunca reenviado.
- **Uma ordem por ciclo**: trava de ciclo (`ITradingLock`) impede dois ciclos simultâneos.

### Limites de risco — implementados

Perda diária 2% · drawdown 15% · exposição 20% por ativo · 5 posições · 2 contratos futuros ·
**risco em jogo somado 3%** · **mesmo ativo e direção 60% do somado** (os dois últimos, novos).
Perda diária e drawdown contam resultado **realizado e aberto** (vêm da equity). Ordem que só reduz
posição nunca é bloqueada. Travar é automático; **destravar é sempre humano** e persiste no banco.

### Persistência, observabilidade e recuperação

Candles, operações, decisões (`TradingDecisions`, com parâmetros, variáveis e versão do código),
intenções de ordem, auditoria, diário para a IA, execuções de backtest. Avisos por Telegram
(comandos só de consulta ou que reduzem risco). Recuperação após queda: posição encontrada na
corretora é **adotada** pelo livro; o resto vira "não confirmada".

### Backtest e testes

Motor barra a barra com as mesmas regras do robô: sinal no fechamento, execução na abertura seguinte,
stop com gap executando na abertura, **stop vence o alvo na barra ambígua** (e a operação fica
marcada), custos, IR mensal, CDI real do BCB no caixa. Medidores de sobreajuste: **PBO por CSCV** (70
partições) e **Sharpe Deflacionado**. Monte Carlo sobre as operações. 425 testes automatizados
(313 de domínio, 7 de aplicação, 97+6 de infraestrutura) e 33 no gateway.

### Histórico operacional

**Nunca operou com dinheiro real.** O critério declarado para ligar a conta real são 30 pregões
seguidos no MT5 demo sem divergência de conciliação, e esse teste **não rodou** — os serviços sobem
como filhos da sessão do agente e morrem com ela; virar serviço do Windows ainda não existe.

### O diagnóstico que importa, e ele é negativo

Está medido e documentado em [referencias.md](referencias.md): **nenhuma das estratégias tem
vantagem bruta**. Zerando todos os custos, o profit factor fica entre 0,86 e 1,03 — ou seja, ganho
bruto igual à perda bruta. As duas únicas que ganharam dinheiro na grade são as de **pior PBO** (0,557
e 0,657), com Sharpe observado abaixo do que o acaso entrega no melhor de N tentativas. O custo não é
a causa do prejuízo; é o que transforma um empate em prejuízo.

**Consequência para esta pesquisa:** nada aqui será avaliado por "quanto rende". O que vale avaliar é
se reduz risco, se torna a execução mais confiável, ou se é uma **hipótese de entrada nova** — porque
é da entrada que falta vantagem.

---

## 2. Alcance da pesquisa e critério de seleção

**Não analisei "todos os robôs do GitHub".** O que foi lido:

- os 13 projetos da rodada de 07–08/11/2026 ([referencias.md](referencias.md));
- 10 repositórios acrescentados em 15/11/2026, abaixo;
- o `copy-exness`, projeto local do mesmo autor, de onde veio a proteção da posição.

Critério: (a) WIN/WDO explicitamente, (b) MQL5/MT5, NTSL/Profit ou Python com MT5, (c) componentes de
**execução, risco ou validação** de qualquer mercado. Excluídos: repositórios só de README, cursos,
e indicadores isolados sem regra de operação.

| projeto | commit | linguagem | licença | manutenção |
|---|---|---|---|---|
| [EarnForex/ATR-Trailing-Stop](https://github.com/EarnForex/ATR-Trailing-Stop) | `b12d32b` | MQL4/MQL5 | **Apache-2.0** | ativa (03/2026) |
| [vinirex7/Tradebot-WIN-WDO](https://github.com/vinirex7/Tradebot-WIN-WDO) | `64761bc` | MQL5 | **MIT** | 07/2026 |
| [codedpro/mt5-trade-split-manager](https://github.com/codedpro/mt5-trade-split-manager) | `5b9a96f` | MQL5 + Python | **MIT** | 07/2026 |
| [ReneMilare/Setup-Allegro-Stormer](https://github.com/ReneMilare/Setup-Allegro-Stormer) | `c952ae5` | MQL5 | **sem licença** | 12/2019 |
| [guilhermeRangel/strategy_wdo_auction_NTSL](https://github.com/guilhermeRangel/strategy_wdo_auction_NTSL) | `63b2109` | NTSL | **sem licença** | 02/2025 |
| [venozo/profitchart](https://github.com/venozo/profitchart) | `ab16974` | NTSL (298 arquivos) | **sem licença** | 02/2021 |
| [Rpinto003/mini-dolar-strategy-v4](https://github.com/Rpinto003/mini-dolar-strategy-v4) | `28062cb` | Python | **sem licença** | 12/2024 |
| [afg1996-sketch/ntsl-studio](https://github.com/afg1996-sketch/ntsl-studio) | `30b1821` | HTML (1 arquivo) | sem licença | 05/2026 |
| [freqtrade/freqtrade](https://github.com/freqtrade/freqtrade) | `5197bed` | Python | **GPL-3.0** | muito ativa |
| [nautechsystems/nautilus_trader](https://github.com/nautechsystems/nautilus_trader) | `1298203` | Python/Rust | **LGPL-3.0** | muito ativa |

**Licenças, antes de qualquer coisa:** GPL-3.0 (freqtrade) e LGPL-3.0 (nautilus) **não permitem copiar
código** para este projeto; valem como conceito. "Sem licença" significa **todos os direitos
reservados** — ler é legítimo, copiar não. Só Apache-2.0 e MIT permitiriam reuso com atribuição, e
mesmo nesses casos as ideias foram reimplementadas em C# porque o original é MQL5.

---

## 3. O que vale incorporar

| Projeto | Evidência no código | Recurso interessante | Limitações | Aplicação aqui | Prioridade |
|---|---|---|---|---|---|
| EarnForex/ATR-Trailing-Stop | `MQL5/Experts/MQLTA MT5 ATR Trailing Stop.mq5:264–305` | Respeita `SYMBOL_TRADE_STOPS_LEVEL` e `SYMBOL_TRADE_TICK_SIZE` **lidos da corretora**; ativação por múltiplo de ATR; `NewSL > SLPrice` como catraca | Arrasta do **preço atual**, não do extremo; arredonda ao tick mais próximo (pode apertar além da fórmula); sem passo mínimo; faz **retry em laço** no `PositionModify` | **Já temos melhor** na catraca, no arredondamento e no passo. O que falta é o que ele tem e nós não: **ler as especificações do contrato da corretora** | **P0** (especificações) |
| vinirex7/Tradebot-WIN-WDO | `Include/RiskManager.mqh:26–121`, `Experts/DualTrendScalper.mq5:191–203`, `Include/SignalEngine.mqh:73–78` | Pausa de drawdown **persistente** entre reinícios; parâmetros e janelas de horário **independentes por ativo**; M15 só para o filtro de tendência, M5 para o sinal; lote pelo risco em R$ | `CalcularLote` **força o lote mínimo** quando o risco não cabe, e `RiscoViavel` tolera **50% acima** do autorizado; a perda diária conta só resultado **realizado** (perda aberta não arma a trava); a pausa **expira sozinha** | Pausa persistente e parâmetros por ativo **já existem** aqui (banco + `StrategyAssignment`), e aqui nada destrava sozinho. Confirma a arquitetura. O M15 como filtro de regime é hipótese a testar | **P1** (hipótese M15) |
| codedpro/mt5-trade-split-manager | `bulk-add-signals.mq5:274–300, 580–660` | **Saída parcial como N posições irmãs** com alvos escalonados (60/10/10/10/10), em vez de fechar parte de uma posição; valida o lado de SL/TP contra o mercado e **recusa** ordem do lado errado | Projetado para ouro/prata com lote fracionário; com 2 contratos de teto no WIN, "dividir" dá 1+1; multiplica ordens e requisições | **Resolve o impedimento** que me fez deixar a realização parcial de fora: sem posição irmã, seria preciso volume mutável e conciliação parcial, e hoje volume divergente trava o robô (com razão) | **P1** |
| ReneMilare/Setup-Allegro-Stormer | `Allegro_Stormer.mq5:36–47` (UTF-16) | **Pausa após N perdas no dia** (`numeroPerdas=3`); **intervalo mínimo entre operações** (`proxima_operacao=5` min); break-even em 0,5 ATR travando 0,1 ATR de ganho; expiração de ordem pendente | Sem licença; 2019; sem evidência de resultado | As duas primeiras são travas que **não existem** aqui e atacam diretamente o excesso de operações (2.800 em 3 anos no `level-bounce`) | **P1** |
| freqtrade | `freqtrade/plugins/protections/{stoploss_guard,cooldown_period,max_drawdown_protection,low_profit_pairs}.py` | Família de **proteções plugáveis** que só **bloqueiam entrada**, nunca forçam saída: N stops em janela → pausa; cooldown por ativo; drawdown em janela; ativo de baixo resultado bloqueado | **GPL-3.0: não copiar.** Projetado para cripto 24/7; a janela em minutos não conhece pregão | O desenho é o certo para generalizar as travas acima, e a invariante dele é a mesma nossa (só bloqueia entrada). Reimplementar como cadeia de guardas | **P1** (desenho) |
| nautilus_trader | `crates/execution/src/reconciliation/positions.rs:16–74` | Conciliação com **tolerância declarada** (0,01%) e separação entre divergência reconciliável (gera execução inferida) e não reconciliável | **LGPL-3.0**; Python/Rust; **infere execução** para casar com a corretora — filosofia oposta à nossa, que trava | A tolerância explícita já adotamos (meio tick no stop). **Inferir execução fica rejeitado**: num robô de um operador, inferência errada mexe em dinheiro real | referência |
| venozo/profitchart | 298 arquivos NTSL (`ATR.txt`, `ABERTURA_DEQUINZE.txt`, `AGRESSAO.txt`…) | Catálogo de indicadores de Profit, incluindo os de **agressão/fluxo** (`Agression_Letti`, `AgressiveBars`) | Sem licença; indicadores soltos, sem regra de operação nem resultado; **fluxo exige dado que não temos** | Só confirma que fluxo de ordens pede livro/negócios tick a tick, e o `mt5-gateway` não expõe isso. Sem dado, não há hipótese testável | descartado |
| guilhermeRangel/strategy_wdo_auction_NTSL | `WDO_Leilao` (arquivo inteiro) | — | **Compra mais contratos a cada 5 pontos contra a posição** (`proximaRecompra := preco - ptsRecompra`), sai a N pontos do **preço médio**, e **não tem stop nenhum** (`grep` por stop/loss: zero resultados). O README pede "permitir ao menos 10 contratos" | **Rejeitado.** É preço médio contra a posição, o mecanismo que o projeto proíbe. Perda sem teto com curva bonita até o dia que não é | rejeitado |
| Rpinto003/mini-dolar-strategy-v4 | `.env` **versionado** no repositório; 25 arquivos de log de 2024 commitados | — | Sem licença, segredo versionado, abandonado desde 12/2024 | **Rejeitado**, e serve de lembrete: nada de `.env` no Git (aqui é `user-secrets`) | rejeitado |
| afg1996-sketch/ntsl-studio | `index.html` (1 arquivo) | Editor NTSL no navegador | Sem licença, sem estratégia | descartado | — |

### Classificando a evidência

Como o pedido exige, separando o que é o quê:

- **Ideia interessante, sem implementação consistente:** fluxo de ordens (profitchart), gain lock
  (Tradebot).
- **Implementação tecnicamente consistente:** EarnForex (10 anos de manutenção, trata retcode e
  `stops_level`), freqtrade e nautilus (CI, testes, muitos usuários), mt5-trade-split-manager (CI
  compila o EA e roda testes Python).
- **Estratégia com resultado histórico reproduzível:** **nenhuma.** Tradebot-WIN-WDO documenta um
  `Walkforward_Config.md` mas **não publica resultado**; Allegro-Stormer e as NTSL não publicam nada
  reproduzível; `strategy_wdo_auction_NTSL` fala de "evidência de backtest" com replay manual.
- **Resultado validado fora da amostra:** nenhuma.
- **Resultado real verificável:** nenhuma.

Isso reforça o que [referencias.md](referencias.md) já tinha medido: os dois únicos projetos públicos
que mediram WIN M5 com honestidade (`lara-ml-trading`, `backtest-analysis`) chegaram a **nenhum poder
preditivo** (AUC 0,53 fora do treino; R² negativo com divisão temporal).

---

## 4. Estratégias de entrada: o que testar, e como definir

As entradas atuais não têm vantagem bruta. Estas são **hipóteses**, cada uma com definição objetiva e
critério de rejeição. Nenhuma é recomendação.

### A ideia de 1, 5 e 15 minutos, com papéis distintos

É o desenho certo, e o único projeto WIN/WDO decente desta rodada usa uma versão dele (M15 para a
tendência, M5 para o sinal — **sem M1**). O que precisa ficar objetivo antes de medir:

| papel | tempo | definição proposta (objetiva) |
|---|---|---|
| contexto/regime | M15 | **alta**: fechamento > EMA(21) **e** EMA(21) subindo nas últimas 3 barras. **baixa**: espelho. **lateral**: o resto, ou ADX(14) < 20 |
| formação | M5 | **correção**: ≥ 2 barras com máximas e mínimas menores (alta) dentro do regime. **retomada**: fechamento rompe a máxima da última barra da correção |
| gatilho | M1 | o rompimento da retomada acontece **no M1**, reduzindo o atraso de entrada de até 5 minutos para até 1 |

**O risco desse desenho, dito antes de medir:** EMA de M15, ADX de M15 e VWAP do dia são todos
derivados do **mesmo preço**. Três indicadores concordando não são três confirmações independentes —
é a mesma informação três vezes, e tratar isso como confirmação é o caminho mais curto para
sobreajuste. O M1 como gatilho é a parte com chance real de pagar, porque muda a **execução** (menos
atraso), não a informação.

**O que falta:** não há M1 no banco (só M5). Medir isto exige coletar M1 de WIN e WDO primeiro.

**Medido em 15/11/2026, com gatilho em M5 — reprovado.** A versão com os papéis separados (M15 para o
regime, M5 para a formação, stop de entrada para o gatilho) está implementada como `regime-pullback` e
não passa: profit factor 0,79 no WIN e 0,63 no WDO fora da amostra, e **0,85 e 0,91 zerando todos os
custos**. O aviso escrito acima — de que EMA, ADX e VWAP são a mesma informação em escalas diferentes
— foi confirmado pela medição. Números e ressalvas na **seção 10.1**.

### As outras hipóteses, e o que já se sabe de cada

| hipótese | estado | próximo passo honesto |
|---|---|---|
| Tendência com correção e retomada | `dunnigan-pullback` implementado: PBO 0,000 mas **perde em todas as células** (−R$ 6.124) | a versão multi-tempo acima, com M1 como gatilho |
| Rompimento com **reteste** | **não implementado** — hoje o rompimento entra no rompimento | medir reteste contra rompimento direto nos mesmos sinais; é uma variante, não estratégia nova |
| Rompimento da faixa de abertura | implementado (`level-breakout`, `nivel=0`): **a ordem se inverte** entre dentro e fora da amostra; PBO 0,900 com 72 células | **reprovado**. Não insistir sem hipótese nova |
| Reversão à média em lateral | `rsi-mean-reversion` (D1) e `level-bounce` (M5) perdem; o alvo de 5% pedido **não existe** no WIN (amplitude média do dia: 1,805%) | medir o `level-bounce` **restrito ao regime lateral** do M15 — hoje ele opera em qualquer regime |
| VWAP, volatilidade, liquidez | VWAP já é filtro em três estratégias; ATR já dimensiona | filtro de ATR **mínimo** (não operar dia morto) é barato de medir |
| Fluxo de ordens | **impossível hoje** | o `mt5-gateway` não expõe livro nem negócios tick a tick. Sem o dado, não medir |
| Filtro de notícias | não implementado | precisa de calendário econômico; fonte legítima e gratuita é o problema |

### Filtros: a regra de ouro que o projeto já aprendeu

Todo filtro tem de ser medido **contra a versão sem ele**, nos mesmos dados, e fora da amostra. Já
medido aqui: o filtro de ADX "melhora" o `level-breakout` (de −6,78% para −4,90%) e **não transforma
vantagem negativa em positiva**. E o filtro da IA, quando afrouxado para passar, descobriu que o
melhor a fazer era **não operar** — o ganho vinha de operar menos, não melhor.

### WIN e WDO são ativos diferentes

Os números desta própria sessão mostram isso: a mesma proteção, nas mesmas regras, mudou o
`level-breakout` do WIN de −9,05 para −6,45 de expectativa e o do WDO de −27,64 para −27,59 (nada), e
o `level-bounce` do WDO de 1.694 operações para 774. **Parâmetro calibrado em um não vale no outro**,
e as tabelas sempre separadas.

---

## 5. Auditoria do stop loss

### Stop inicial

| requisito do pedido | estado aqui |
|---|---|
| comparar stop técnico, ATR, fixo e combinações | **os três existem** no catálogo: técnico (`dunnigan`, extremo da correção), ATR (`sma-cross`, `donchian`, `level-breakout`), fixo em pontos (`ema-vwap`) e % do preço (`level-bounce`). Nunca foram comparados **entre si na mesma estratégia** |
| rejeitar entrada cujo stop não cabe no risco | **implementado**: `PositionSizer` arredonda para baixo e devolve 0; a entrada é ignorada com o motivo no extrato. **Não** força o lote mínimo (o Tradebot força, e tolera 50% acima) |
| dimensionar pela perda monetária estimada, com custos e slippage | **implementado**: slippage, taxas de ida e volta, corretagem fora do orçamento e reserva de gap overnight |
| respeitar mínimo, incremento, margem e exposição agregada | **lote e incremento sim** (`LotSize`), **exposição agregada sim** (3% de risco em jogo, novo). **Margem: não existe no modelo** — ver lacuna L3 |
| não confundir margem com capital arriscável | o risco é sempre % do **patrimônio**, nunca da margem livre. Mas sem leitura de margem, o robô **não sabe** se a ordem cabe na garantia |

### Proteção depois da entrada

| requisito | estado |
|---|---|
| confirmar envio e aceitação do stop | **implementado**: `OrderResult.StopConfirmed`; stop não registrado na corretora **trava o robô** |
| stop rejeitado, execução parcial, timeout, resultado incerto | rejeição: o livro fica apertado e a conciliação do ciclo seguinte reinstala. Timeout/incerto: `OrderIntent` gravada antes do envio, **nada é reenviado**, a conciliação decide. **Execução parcial: volume divergente trava** — correto, mas significa que saída parcial exige o desenho de posições irmãs |
| priorizar proteção mantida na corretora | **é a ordem de preferência**: o stop vai junto com a entrada e cada alteração é enviada. O stop interno é rede, e isso está dito no código |
| dizer exatamente o que depende da aplicação | **o alvo** (só vigiado internamente quando a corretora não o aceita), **o encerramento de day trade**, **a execução do stop quando a corretora não aceitou o nível**. Tudo isso morre se o processo cair — e, como os serviços hoje são filhos da sessão, essa é a lacuna mais perigosa (L1) |
| gaps e slippage: stop não garante preço | **modelado**: no backtest o stop com gap executa na abertura, e o dimensionamento reserva o p90 do gap adverso. O pior caso medido na nossa base (WIN, 26/10/2026: 14,9% de gap) **não é dimensionável** — é contido por teto de contratos e por zerar no fim do pregão |

### Trailing e proteção de lucro

| requisito | estado |
|---|---|
| comparar trailing por estrutura, ATR e distância fixa | **ATR e percentual implementados** e selecionáveis (`TrailMode`). **Por estrutura não** (ex.: mínima das últimas N barras) |
| gatilhos de ativação, frequência e passo mínimo | **implementados**: `ActivateAtR`, decisão só em barra fechada, `MinStepFraction` |
| nunca afastar o stop automaticamente | **invariante testada** (`Nunca_afrouxa_um_stop_ja_aceito`, `O_stop_que_a_protecao_moveu_nunca_volta_para_tras`) |
| break-even considerando custos e saída cedo demais | **implementado com os custos reais** (`BreakevenCushion`), e **desligado por medição**: derruba o acerto em 6 a 8 pontos sem melhorar a expectativa |
| parciais vs saída integral | **não implementado**; impedimento identificado e caminho definido (posições irmãs) |
| registro auditável de cada alteração e motivo | **implementado**: `stop.movido`, `stop.conciliado`, `stop.reinstalado`, com valor de origem, destino e motivo |

### As lacunas reais, em ordem de gravidade

**L1 — Nada garante que o robô esteja no ar.** É a lacuna mais grave e não é código de trading: API,
workers e gateway sobem como filhos da sessão do agente. Tudo o que depende da aplicação (alvo
interno, encerramento de day trade, stop que a corretora recusou) desaparece com ela. O teste de 30
pregões, que é o critério para a conta real, está bloqueado por isso.

**L2 — As especificações do contrato eram fixas no código e nunca conferidas com a corretora.**
*(Corrigido em 15/11/2026 — ver P0.1. O diagnóstico abaixo é o que havia.)*
`InstrumentSpec` tem tick e multiplicador em tabela (`WIN → 5 e 0,20`; `WDO → 0,5 e 10`), e o
`mt5-gateway` lê `symbol_info` **só para o modo de preenchimento** (`backends.py:_filling`). Não
expõe `trade_tick_value`, `trade_tick_size`, `volume_min/step/max`, `point`,
`trade_stops_level` nem `trade_freeze_level`. Consequências concretas:

- se a B3 mudar a especificação, ou se o símbolo resolvido tiver especificação diferente da esperada,
  **o dimensionamento e o arredondamento do stop ficam errados em silêncio**;
- o robô pode mandar stop mais perto do preço do que a corretora aceita (`stops_level`) e levar
  recusa evitável — o EarnForex trata isso desde sempre;
- dentro do `freeze_level` a corretora recusa **qualquer** modificação, inclusive proteger a posição.

**L3 — Margem de garantia não existia no modelo.** *(Corrigido em 15/11/2026 — ver P0.4.)* O robô dimensiona por risco e por teto de
contratos, nunca pergunta se a garantia cobre. Numa conta pequena, a recusa por margem aparece como
ordem recusada genérica.

**L4 — Nenhuma trava por sequência de perdas, nem intervalo mínimo entre operações.** O
`level-bounce` fez 2.800 operações em 3 anos; cada uma paga custo, e o custo é o que transforma
empate em prejuízo.

**L5 — Sem comparação de tipos de stop na mesma estratégia.** O catálogo tem quatro famílias de stop,
e nunca foram medidas uma contra a outra com o resto igual.

---

## 6. Gestão de risco independente dos sinais

O que o pedido lista, conferido um a um:

| item | estado |
|---|---|
| risco máximo por operação e exposição total | **sim** (1% por operação configurável; 3% de risco em jogo somado; 20% por ativo; 2 contratos) |
| limite diário de perda | **sim**, 2%, trava o robô |
| limite **semanal** | **não existe** |
| drawdown máximo e parada | **sim**, 15% |
| realizado **e** não realizado nos limites | **sim** — vêm da equity, que já carrega o aberto |
| posições e ordens pendentes de **todas** as estratégias | **sim** para posições (o teto agregado soma a carteira). Ordens pendentes: o stop de entrada armado **não** entra na conta do risco em jogo — lacuna menor, porque ele expira no fim da barra seguinte |
| limite de operações e pausa após perdas | **não existe** (L4) |
| bloqueio por dado atrasado, desconexão ou falha | **sim**: cotação mais velha que `MaxQuoteAgeSeconds` é mercado fechado; MT5 desconectado encerra o ciclo; conta logada de tipo diferente do modo **trava**; patrimônio indisponível adia a entrada |
| cancelamento de pendentes e zeragem por política explícita | **sim**: `Disarm` a cada barra nova, `DayTradeFlattenAt`, "zerar tudo" manual que também trava |
| persistência dos bloqueios após reinício | **sim**, `TradingState` no banco, e **nada destrava sozinho** |
| botão de emergência e critérios de retomada | **sim**, trava/destrava no painel com auditoria; retomada exige ação humana |
| sem martingale, sem aumento após perda, sem preço médio contra a posição | **respeitado**, e foi o motivo de rejeitar `strategy_wdo_auction_NTSL` e o aumento contra o preço do NewRobot |

**Falta:** limite semanal, trava por sequência de perdas, cooldown entre operações e margem. Os três
primeiros têm um desenho pronto para copiar conceitualmente (as `protections` do freqtrade), e todos
compartilham a invariante que já é nossa: **bloqueiam entrada, nunca forçam saída**.

---

## 7. Robustez operacional

| item | estado |
|---|---|
| separação sinais / risco / execução / conciliação | **boa**: `Strategies` → `RiskManager` → `IOrderExecutor` → `ReconcileAsync`, com o domínio puro |
| prevenção de ordem duplicada | **sim**: trava de ciclo, `ClientOrderId` único, **sem retry** no cliente HTTP |
| identificação única de sinais, ordens e operações | **sim**: `TradingDecision`, `OrderIntent.ClientOrderId`, ticket da corretora, `PaperFill` |
| conciliação após timeout, reconexão e reinício | **sim**, e é o ponto forte: intenção gravada antes do envio, adoção de posição encontrada, divergência **trava** |
| rejeição, execução parcial, cancelamento | rejeição e cancelamento sim; **execução parcial trava** (consciente) |
| corrida entre stop, alvo, saída manual e sinal novo | ordem fixa no ciclo (conciliação → marcação → stops → day trade → estratégias) com trava de ciclo; saída manual pega a mesma trava |
| netting vs hedging | **não tratado explicitamente**. Na B3/MT5 a conta é netting; o robô assume uma posição por alocação e **trava** se achar posição dele sem registro. Duas alocações no mesmo contrato são impedidas |
| tick size, tick value, arredondamento, **especificações reais** | arredondamento sim; **especificações reais não** (L2) |
| vencimento e troca de contrato | `ResolveSymbolAsync` resolve o contrato vigente (`WIN` → `WINZ26`); a **rolagem** com posição aberta não tem regra explícita |
| horários e encerramento | `B3Calendar` em horário de Brasília, janela de entrada, encerramento de day trade |
| dados fora de ordem, candle incompleto, sincronia | **sim**: só barra fechada (`OpenTime + barLength <= now`), `MarkProcessed` por barra, candles ordenados |
| logs estruturados, alertas, latência | logs com motivo, auditoria, Telegram, e a latência de cada ordem fica em `OrderIntent` |
| segredos e separação demo/produção | `user-secrets`/variáveis de ambiente, nada versionado; `ExecutionPolicy` **trava** se a conta logada não corresponde ao modo; conta real exige dois sinalizadores |
| retry não pode reenviar às cegas | **respeitado**, e é regra do `CLAUDE.md` |

**Lacunas:** L2 (especificações), rolagem de contrato com posição aberta, e L1 (hospedagem), que é a
que impede o teste que validaria todo o resto.

---

## 8. Validação sem maquiar

O que já existe aqui e que a maioria dos projetos pesquisados **não** tem:

- custos reais (emolumentos, corretagem, slippage em ticks) e **IR mensal**;
- CDI diário real do BCB no caixa — e é por isso que a coluna "retorno" engana: uma estratégia que
  perde no bruto termina com retorno positivo. **O que decide é expectativa por operação e profit
  factor**;
- separação cronológica dentro/fora da amostra, **walk-forward** e **PBO por CSCV** com 70 partições;
- Sharpe Deflacionado (quanto o acaso entrega no melhor de N tentativas);
- MAE/MFE por operação, Monte Carlo, barra ambígua marcada quando stop e alvo caem na mesma barra
  (e o **stop** vence, premissa conservadora);
- reserva de gap overnight medida na própria base.

**O que falta, declarado:**

1. **Dados de tick.** Toda lógica intrabarra (qual veio primeiro, stop ou alvo) é resolvida por
   premissa, não por dado. Há 90.000 barras M5 e **nenhum tick**. A marcação de ambiguidade torna
   isso visível, mas não resolve.
2. **Nenhum M1**, então o gatilho de 1 minuto não é mensurável hoje.
3. **Estresse com custos maiores e atrasos** não é sistemático — existe a medição com custo zero (que
   produziu o diagnóstico central), mas não o inverso.
4. **Demo antes de real**: o critério existe (30 pregões sem divergência) e **não foi executado**.

### Como ler uma tabela de resultado aqui

Por ativo e estratégia, com número de operações e período; acerto **com a incerteza**; ganho médio,
perda média e expectativa líquida **com margem de 95%**; profit factor; drawdown; MAE/MFE; dentro e
fora da amostra. O exemplo completo desta sessão está em
[PROTECAO_DA_POSICAO.md](PROTECAO_DA_POSICAO.md) — e a leitura que ele exige é exatamente a que o
pedido pede: **acerto alto não é lucro**. O `level-bounce` do WIN com proteção acerta 44,1% contra
39,6% sem, e a expectativa **piora** (−5,36 → −6,10).

---

## 9. Recomendação executável

### Backlog

**P0 — Confiabilidade. Nada de estratégia até isto estar de pé.**

| # | O que | Estado | Critério de aceite |
|---|---|---|---|
| P0.1 | Expor as especificações do contrato no gateway e **conferir** contra `InstrumentSpec`; divergência **trava** o robô | **feito** (15/11/2026) | `GET /symbols/{s}/spec` devolve tick, valor do tick, volumes, `stopsLevel`, `freezeLevel` e garantia. `ContractSpecCheck` compara tick e valor do ponto com tolerância de 0,1%; divergência trava com o motivo e vira `contrato.divergente` na auditoria. 9 testes de domínio + 3 de integração + 5 no gateway |
| P0.2 | Usar `stops_level` na folga mínima do stop | **feito** (15/11/2026) | A folga é o maior entre o spread e a distância da corretora. Entrada cujo stop cai dentro da distância mínima é **recusada com o motivo**, em vez de enviada |
| P0.3 | Hospedagem que sobrevive à sessão, com log em caminho fixo | **feito** (15/11/2026) | `deploy/instalar-servicos.ps1` publica API e workers em `C:\RoboB3\app`, registra as três tarefas do Windows e manda o log para `C:\RoboB3\logs`. Rodado pelo usuário e verificado: os três processos sobreviveram ao fechamento da sessão. A primeira subida **morreu em duas das três tarefas** e o log em caminho fixo foi o que mostrou por quê — ver P0.5 |
| P0.4 | Margem de garantia: ler da conta e recusar entrada que não cabe | **feito** (15/11/2026) | `/account` devolve `marginFree`; a especificação devolve a garantia de um contrato (de `margin_initial` ou de `order_calc_margin`). Entrada que não cabe é recusada com o motivo e **não trava** o robô. Garantia não informada (zero) não bloqueia |
| P0.5 | Segredos chegarem aos processos hospedados | **feito** (15/11/2026) | `user-secrets` é por usuário e só é lido em Development: publicado em Release, a API morreu por `Auth:SigningKey` ausente e o conector por `ROBOB3_GATEWAY_TOKEN` ausente. O instalador agora gera `C:\RoboB3\ambiente.cmd` a partir do `user-secrets`, com ACL restrita, e cada processo o carrega. O token do conector sai do mesmo `Mt5Gateway:Token` da API, para os dois não divergirem. `-SomenteConfig` troca segredo sem elevação |
| P0.6 | Conferir **qual** conta está logada no MT5 | **feito** (15/11/2026) | Com os três processos no ar, o conector respondia 404 a cada pedido de WIN e WDO: o terminal estava logado em uma conta demo de outra corretora, em USD, sem símbolo da B3. O robô repetia o 404 por ciclo sem travar e sem auditar — 30 pregões assim passariam por "rodando". `Execution:ExpectedLogin` + `ExecutionPolicy.FindAccountMismatch` travam o robô com os dois números na mensagem. Conferir demo/real não pegava: as duas contas eram demo |

**O que a conferência de especificação faz, em uma frase:** o robô pergunta à corretora quanto vale o
tick e o ponto do contrato que vai operar, compara com a tabela que ele tem no código e **trava** se
divergir. Antes disso, uma mudança de especificação da B3 deixaria o dimensionamento e o
arredondamento do stop errados sem nenhum sinal.

**Limitação declarada:** `freezeLevel` é exposto pelo gateway e **ainda não é usado**. Dentro da zona
de congelamento a corretora recusa qualquer modificação, inclusive proteger a posição; hoje isso
aparece como "a corretora não aceitou o novo stop" e a conciliação do ciclo seguinte tenta de novo.
Tratar explicitamente é item de P1.

**P1 — Risco e saída, com medição.**

| # | O que | Arquivos | Critério de aceite |
|---|---|---|---|
| P1.1 | Cadeia de guardas de entrada (conceito das `protections` do freqtrade, reimplementado): N stops em janela → pausa; cooldown por ativo; limite semanal de perda | novo `Domain/Risk/EntryGuards.cs`, `RiskLimits`, `RiskManager`, migração, painel | Cada guarda **só bloqueia entrada**; teste provando que saída e redução continuam passando. Medido com `comparar-protecao` antes de virar padrão |
| P1.2 | Realização parcial como **posições irmãs** (desenho do mt5-trade-split-manager), não como fechamento parcial | `Domain/Paper/PaperAccount.OpenPosition`, `BacktestEngine`, `PaperTradingService` | Conciliação de volume **continua exata** por posição; cada perna é uma operação no extrato; medido com e sem, em R, nos dois ativos |
| P1.3 | Rolagem de contrato com posição aberta: regra explícita | `IMarketDataFeed.ResolveSymbolAsync`, `PaperTradingService` | Troca de `WINZ26` para o seguinte com posição aberta: ou zera antes, ou trava. Teste com símbolo resolvido diferente do da posição |
| P1.4 | Comparar as quatro famílias de stop inicial dentro da mesma estratégia | `StrategyCatalog` (parâmetro de modo de stop), comando de comparação | Tabela por ativo, com margem de 95% e PBO, para ATR / técnico / fixo / percentual |

**P2 — Entradas novas, só depois.**

| # | O que | Critério de aceite |
|---|---|---|
| P2.1 | Coletar **M1** de WIN e WDO | **feito** em 15/11/2026: M1 e M15 entram em toda coleta, e 453.348 barras foram puxadas de uma vez. O M1 cobre 7,5 meses (25/03/2026 a 13/11/2026) — menos que os 12 pedidos, porque o terminal não serve mais do que isso; a janela cresce sozinha daqui pra frente |
| P2.2 | Estratégia de três tempos (M15 regime, M5 formação, M1 gatilho), com as definições da seção 4 | **medido em 15/11/2026 — REPROVADO** (`regime-pullback`, 1 de 5 critérios; profit factor 0,79 e 0,63, e **0,85 e 0,91 com custo zero**). Gatilho medido em M5, não M1, pela profundidade do histórico. Seção 10.1 |
| P2.3 | Rompimento com reteste, como variante do `level-breakout` | **medido em 15/11/2026 — REPROVADO** (`level-retest`, 3 de 5 no WDO e 2 de 5 no WIN). Deu o único profit factor acima de 1 da história do projeto (1,10 no WDO) e ele **não sobrevive** aos outros quatro critérios. Reduz drawdown pela metade: fica como candidato de execução. Seção 10.2 |
| P2.4 | `level-bounce` restrito ao regime lateral do M15 | **medido em 15/11/2026 — REPROVADO** (`level-bounce-lateral`, 2 de 5). O filtro **piora** o profit factor nos dois ativos (0,90 → 0,81 e 0,84 → 0,76): remove mais operações boas que ruins. Seção 10.3 |

### Critérios objetivos para aprovar ou rejeitar qualquer melhoria

**Melhoria de risco ou execução** (P0, P1.1–P1.3) é aprovada por **comportamento**, não por retorno:
teste automatizado que prove a invariante, e nenhuma degradação de expectativa além da margem de 95%.

**Melhoria de entrada ou saída** (P1.2, P1.4, P2) exige, nos dois ativos, separadamente:

1. profit factor > 1 **com** custos, **fora** da amostra;
2. PBO por CSCV < 0,5 sobre a **grade inteira** testada, não a grade podada;
3. Sharpe observado **acima** do limiar que o acaso entrega no melhor de N tentativas;
4. expectativa por operação positiva com a **margem de 95% não cruzando zero**;
5. não piorar o drawdown máximo.

Falhar qualquer um dos cinco = rejeitado e documentado, como já aconteceu com o rompimento da faixa de
abertura, o alvo de 5%, os "3 toques" e o trailing stop do InvestBot.

### Limitações desta análise

- **Não li todo o GitHub.** O alcance e o critério estão na seção 2; a outra sessão em paralelo está
  fazendo a varredura ampla, e não re-clonei nada.
- **Nenhum código externo foi executado.** Conclusões sobre os projetos vêm de leitura de código, não
  de reprodução dos resultados deles. Nenhum deles publica resultado reproduzível.
- **Os números das estratégias são de barra M5**, sem tick. Toda premissa intrabarra permanece
  premissa.
- **`profitchart` tem 298 arquivos NTSL** e li uma amostra (os de agressão e ATR); pode haver algo
  aproveitável nos outros, mas sem licença nada é copiável e sem regra de operação nada é mensurável.
- **Nada aqui autoriza operar com dinheiro real.** O diagnóstico central do projeto continua sendo
  que as entradas atuais não extraem vantagem do mercado neste tempo gráfico.

---

## 10. P2 medido em 15/11/2026: as três hipóteses de entrada, e as três reprovadas

Período: M5 de WIN e WDO, 21/08/2023 a 13/11/2026 (40 meses). Parâmetros escolhidos com os
primeiros 70%; avaliação em **4 janelas sucessivas** que a escolha nunca viu (25/11/2025 a
13/11/2026). Custos de praxe: 0,03% + R$ 0,50/contrato + 1 tick de slippage. PBO por CSCV com 70
partições sobre a **grade inteira**. Reproduzível com
`dotnet run --project src/RoboB3.Api -- medir-estrategia <chave> <base> M5 1200`, e cada rodada
gravou um experimento no banco com a grade, o período e os custos usados.

**Leia a coluna do CDI antes de qualquer outra.** O caixa parado rende CDI na simulação, como numa
conta remunerada de verdade. O CDI do período foi de **13,4%**. Nenhuma das linhas abaixo chega
perto disso — e todas as que mostram retorno positivo o mostram porque o CDI pagou mais do que a
estratégia perdeu.

### 10.1 P2.2 — três tempos gráficos (M15 regime, M5 formação, M5 gatilho): **reprovado**

Implementado como `regime-pullback`: é o `dunnigan-pullback` com **uma única troca** — a tendência
deixa de ser a média do próprio M5 e passa a ser o regime do M15 (EMA subindo e ADX mínimo, pelas
definições da seção 4). Correção, stop de entrada, stop inicial e alvo são os mesmos, calculados
pelos mesmos ajudantes. Assim a comparação mede a hipótese, não duas implementações.

**O M1 ficou fora, e isso é uma mudança do desenho original.** O que o gatilho de M1 compra é menos
atraso entre a retomada e a entrada, e o **stop de entrada já compra isso**: a ordem fica armada
acima da máxima e executa quando o preço toca, não no fechamento da barra seguinte. O que sobraria
para o M1 é o atraso de *armar* a ordem. E há a razão que decide: o banco tem **7,5 meses** de M1
(25/03/2026 a 13/11/2026, ~160 pregões). Dividido em dentro e fora da amostra, sobram ~80 pregões
de cada lado, e um PBO sobre uma grade nessa janela é evidência fraca. A coleta de M1 já roda sozinha
a cada ciclo; em um ano a versão com gatilho de M1 passa a ser mensurável de primeira classe.

| | WIN | WDO |
|---|--:|--:|
| operações fora da amostra | 309 | 141 |
| **profit factor (com custos)** | **0,79** | **0,63** |
| expectativa/op (± 95%) | −19,79 ± 22,61 | −38,31 ± 33,74 |
| drawdown (base `dunnigan`) | 3,12% (0,97%) | 1,11% (0,90%) |
| retorno (CDI no período) | 5,81% (13,45%) | 7,39% (13,34%) |
| PBO | 0,129 | 0,314 |
| Sharpe mensal × limiar do acaso | −0,4774 × 0,6212 | −0,4878 × 0,2387 |
| **profit factor zerando TODOS os custos** | **0,85** | **0,91** |

**Passa 1 dos 5 critérios** (PBO), nos dois ativos. Reprova profit factor, Sharpe, expectativa e
drawdown.

**A linha que importa é a última: sem custo nenhum, o profit factor continua abaixo de 1.** O ganho
bruto é menor que a perda bruta antes de pagar qualquer taxa. Isto não é um problema de custo — é
**ausência de vantagem na entrada**, e repete para esta hipótese nova exatamente o diagnóstico que a
seção 1 já tinha para as oito estratégias antigas. O custo não é a causa do prejuízo; é o que
transforma um empate ruim em prejuízo claro.

**PBO baixo aqui não é consolo, é agravante.** PBO 0,129 significa que a grade escolhe de forma
estável: a estratégia não perdeu por azar numa célula sorteada, ela perde de forma reprodutível em
qualquer célula.

**O que o regime do M15 fez, com cuidado para não afirmar demais.** A comparação direta de número de
operações entre as duas estratégias é **confundida** na maior parte das linhas, porque a otimização
escolheu correções de tamanhos diferentes para cada uma (`setupBars=3` para o regime, `setupBars=4`
para a base). O **único par controlado** — WDO sem custos, `setupBars=3` nas duas — dá 141 operações
contra 131: o regime do M15 admite praticamente a **mesma quantidade** de entradas que a média do
próprio M5, e não muito mais. Nesse par o regime é até **melhor** (0,91 contra 0,62); no WIN é
**pior** (0,85 contra 0,95). Ou seja: **o efeito da troca não tem sinal consistente entre os dois
ativos**, o que é mais uma confirmação do que a seção 4 já dizia — WIN e WDO são ativos diferentes, e
parâmetro calibrado em um não vale no outro. Nenhum dos dois chega a 1.

### 10.2 P2.3 — rompimento com reteste: **reprovado**, e é o caso mais instrutivo da rodada

Implementado como `level-retest`: a mesma regra do `level-breakout`, com o gatilho trocado. Em vez
de entrar no rompimento, espera o preço **voltar a tocar** o nível rompido sem perdê-lo no
fechamento, dentro de uma janela de 6 barras. Stop e alvo pela mesma fórmula, de propósito, para a
comparação medir o gatilho e não um stop diferente disfarçado.

| com custos | WIN reteste | WIN rompimento | WDO reteste | WDO rompimento |
|---|--:|--:|--:|--:|
| operações | 120 | 364 | 104 | 217 |
| profit factor | 0,85 | 0,89 | **1,10** | 0,91 |
| expectativa/op (± 95%) | −27,33 ± 70,86 | −19,46 ± 41,85 | **+14,35 ± 71,21** | −14,76 ± 49,36 |
| drawdown | 2,44% | 5,82% | 0,98% | 3,55% |
| PBO (grade de 72 células) | 0,457 | — | 0,014 | — |
| Sharpe mensal × limiar | 0,0162 × 0,3258 | — | 0,1155 × 0,6908 | — |

**O WDO passou em 3 dos 5 critérios**, com profit factor **acima de 1** e expectativa **positiva**.
É o número mais bonito que este projeto já produziu numa hipótese de entrada. E ele **não é real**.
Quatro razões, todas medidas:

1. **A margem de 95% engole o resultado.** +14,35 ± 71,21 por operação é indistinguível de zero. São
   104 operações; a incerteza é cinco vezes o efeito.
2. **O Sharpe não passa do limiar do acaso.** 0,1155 contra 0,6908 — e o limiar é alto justamente
   porque a grade tem 72 células. É o desconto de "melhor de N tentativas" fazendo o seu trabalho.
3. **Não replica no outro ativo.** WIN dá 0,85, com PBO 0,457, que é o valor que o puro ruído produz.
4. **Zerando os custos, a ordem se inverte.** O reteste cai para 0,88 e o rompimento direto sobe para
   1,03 no WDO; e o PBO do WIN vai a **0,729**, ou seja, a vencedora dentro da amostra fica abaixo da
   mediana fora dela na maioria das partições. Ressalva honesta: ao mudar os custos a otimização
   escolheu **outras células** (`stopAtr` e `targetR` diferentes), então a inversão não é a mesma
   célula piorando — é a escolha da grade mudando de lugar, o que é o próprio sintoma de uma grade
   que não carrega informação.

Este é o falso positivo clássico, e os cinco critérios existem exatamente para pegá-lo. Com três
critérios de cinco e um profit factor de 1,10, a tentação de chamar isso de descoberta é real — e
seria a quinta vez que este projeto encontraria "vantagem" num pedaço de histórico.

**O que sobra de aproveitável, e é a parte útil:** o reteste **corta operações pela metade e reduz o
drawdown substancialmente** em 3 das 4 comparações (2,44% contra 5,82% no WIN; 0,98% contra 3,55% no
WDO; 0,76% contra 3,35% no WDO sem custos), mantendo o profit factor na mesma faixa de 0,85–0,91.
Ele não cria vantagem — **reduz risco pelo mesmo resultado**. Se alguma entrada deste projeto algum
dia tiver vantagem, o gatilho de reteste é o jeito mais barato de tomá-la. Fica registrado como
candidato, não como aprovação: a medição acima não sustenta ligar nada.

### 10.3 P2.4 — `level-bounce` restrito ao regime lateral do M15: **reprovado**

Implementado como `level-bounce-lateral`: o mesmo toque no nível, só nos momentos em que o M15 não
tem direção (EMA(21) sem inclinação **ou** ADX(14) < 20). Mesma grade do original.

| com custos | WIN lateral | WIN original | WDO lateral | WDO original |
|---|--:|--:|--:|--:|
| operações | 207 | 592 | 151 | 279 |
| profit factor | **0,81** | **0,90** | **0,76** | **0,84** |
| expectativa/op (± 95%) | −31,15 ± 45,57 | −18,08 ± 34,36 | −47,17 ± 68,20 | −37,09 ± 62,08 |
| drawdown | 4,00% | 6,78% | 3,11% | 6,18% |
| PBO (54 células) | 0,100 | — | 0,200 | — |

**O filtro faz o contrário do que a hipótese dizia.** Ele corta de 592 para 207 operações no WIN e de
279 para 151 no WDO, reduz o drawdown nos dois — e **piora o profit factor nos dois** (0,90 → 0,81 e
0,84 → 0,76). Quer dizer: entre as operações que o filtro remove, há proporcionalmente **mais boas
que ruins**. A intuição de que "um nível segura num mercado sem tendência" não se sustenta nestes
dados, ou pelo menos a definição de lateral por EMA e ADX do M15 não seleciona os momentos em que ela
valeria.

É o mesmo padrão já registrado na seção 4 para o filtro de ADX, agora mais forte: o filtro melhora o
drawdown porque **opera menos**, e operar menos não é o mesmo que operar melhor.

### 10.4 O que estas três medições mudam no diagnóstico do projeto

- **O diagnóstico central fica mais forte, não mais fraco.** Eram oito estratégias sem vantagem
  bruta; agora são onze. E a medição com custo zero do P2.2 fecha a dúvida que ainda cabia: a falta de
  vantagem está **na entrada**, não no custo.
- **Nenhum dos três mecanismos propostos é inútil como código** — os dois últimos reduzem drawdown
  de forma consistente. Mas reduzir risco de uma entrada sem vantagem é reduzir o tamanho do
  prejuízo, não produzi-lo menor que zero.
- **O caminho de "mais um filtro" parece esgotado neste tempo gráfico.** Três filtros/gatilhos novos,
  medidos com a régua fixada antes, e nenhum atravessa. Insistir numa quarta variação da mesma
  família tem retorno esperado baixo.
- **O que ainda não foi tentado e não é "mais um filtro":** dado que o projeto não tem (fluxo de
  ordens, livro, negócio a negócio — e o `mt5-gateway` não expõe), e horizonte diferente do
  intradiário de 5 minutos. As duas são mudanças de premissa, não de parâmetro.
- **Nada aqui autoriza operar.** As três entradas estão no catálogo e **nenhuma está alocada**; o
  robô segue travado, o envio de ordens segue desligado e a conta real nunca foi ligada.

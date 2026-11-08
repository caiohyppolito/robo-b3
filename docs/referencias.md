# Análise dos projetos de referência

Analisados em 07/11/2026. Os repositórios foram clonados só para leitura: **nenhum código externo foi executado, instalado ou copiado**. As ideias adotadas foram reimplementadas no nosso código. Os caminhos citados são dos repositórios originais, no commit indicado.

## Escopo efetivamente analisado

| Projeto | Commit | Data | Licença |
|---|---|---|---|
| Euricojr/Dashboard-Backtesting-Python ("FinSense") | `1d951588e9a6` | 2026-05-27 | MIT |
| api-evangelist/dadosb3-com | `8d11316343fa` | 2026-11-05 | sem arquivo de licença |
| MarceloPCF/COIR | `ae53a039a4a3` | 2026-11-06 | **AGPL-3.0** (a pasta `legacy/` é MIT) |
| stocksharp/stocksharp | `455717557a9d` | 2026-10-25 | **proprietária** (`LICENSE`, `NOTICE`) |
| GwakJunwoo/24H2_Sogang_Robo_Advisor | `952827ccda95` | 2024-11-27 | MIT |
| viniciusbarbosapaiva/bot-mini-indice | `70e38d73c90a` | 2021-07-13 | MIT |
| andreolvgomes/NewRobot (MQL5) | `eb0afdbd9a5c` | 2021-05-15 | sem licença |
| yllvar/Kalshi-Quant-TeleBot | `148ca12f1eb5` | 2026-01-09 | o README cita MIT, mas não há arquivo de licença |
| Tópico `investimentos` (Python): priharumi/Agente_B3 | `4b00df38e2ab` | 2026-06-15 | sem licença |
| Tópico `investimentos`: gveronezg/InvAI | `a0904695ec2e` | 2025-04-09 | MIT |
| Tópico `investimentos`: Arthurgs27/analise-carteira-python | `656c51e0510e` | 2026-07-29 | sem licença |
| Tópico `investimentos`: KauaCastroBR8/RDII | `7408c44591cd` | 2026-06-07 | só um badge no README, sem arquivo |
| Perfil httpsDeni: DASHBOARD_GERENCIADOR_OPERACOES | `476296766cc6` | 2026-10-05 | MIT declarada só no `Cargo.toml` |
| Perfil httpsDeni: TradingAgents (fork de TauricResearch) | `be952b8eccb4` | 2026-09-07 | Apache-2.0 |

**Descoberta:** da página do tópico `investimentos` foram lidos 20 dos 22 repositórios; os outros 2 ficam atrás de "carregar mais". Do perfil httpsDeni, 30 de 46. Os demais repositórios do tópico tratam de IR, renda fixa, fundos ou previdência. Os demais do perfil são forks de segurança e ferramentas sem relação com trading, e um deles é um cheat de jogo. Nenhum desses foi analisado.

## Matriz de aproveitamento

| Projeto | Evidência no código | Ideia aproveitável | Benefício | Compatibilidade | Esforço | Limitações | Decisão |
|---|---|---|---|---|---|---|---|
| FinSense | `Live_Bot_MT5/scalper_win.py`, `backtester.py`, `screener_tecnico.py:calculate_atr_adx`, `app.py:monitor_posicoes_encerradas` | Estratégia WIN M5: cruzamento EMA9×SMA21 filtrado pela VWAP, com stop e alvo fixos em pontos. Filtro de regime: ADX14 > 25, ATR% > 2%, liquidez de 20 dias ≥ R$ 5 mi. MAE/MFE e alerta por operação. Stop e alvo na mesma barra: conta o stop | Estratégia intradiária candidata; filtro de regime; observabilidade | Média (Python procedural) | S/M | Backtest sem custos; otimização dentro da amostra; RSI semanal com informação do futuro; o Telegram envia ordens de qualquer chat | **Ideias adotadas e reimplementadas** |
| NewRobot | `Include/NewRobot/ManagerExpert.mqh`, `Signal/SignalDunnigan.mqh`, `ManagerRisk.mqh` | Setup Dunnigan (≥ 3 barras com máximas e mínimas menores → BUY STOP na máxima anterior + 5); break-even em degraus; saídas parciais; limites diários só bloqueiam entradas | Estratégia WIN candidata; gestão de saída que só reduz | Baixa (MQL5) | M | Sem licença; **aumenta a posição contra o preço (até 4× o risco)**; IOC fixo; não confere o retcode | Ideias registradas. Dunnigan depende de ordem stop de entrada (pendente). Aumento contra o preço **rejeitado** |
| StockSharp | `Messages/StateValidator.cs`, `OrderSnapshotHolder.cs`, `Algo.Testing/Emulation/MarketEmulator.cs:381`, `Algo/Slippage`, `Algo/Latency`, `Strategy.cs:1735` | Estados de ordem; slippage e latência medidos; caminho OHLC dentro da barra; modo "só reduzir"; regras de risco plugáveis | Execução e backtest mais realistas | Alta (C#) | S/M | **Licença proprietária: só conceitos.** Sem conector MT5/B3 neste repositório; o adaptador de risco destrava sozinho | Ideias adotadas: slippage, latência, stop primeiro em barra ambígua |
| COIR | `coir/domain/nota.py`, `coir/parsing/conciliar.py`, `coir/parsing/bovespa.py:74-97`, `coir/engine/rateio.py`, `tests/fixtures/notas/` | Leitura da nota SINACOR (a Clear usa a gramática da XP); custos por categoria (liquidação, emolumentos, ISS, IRRF); conferência da nota ao centavo; rateio dos custos pelo maior resto | Conciliar custos reais com o modelo de custo do backtest | Média | M/L | **AGPL: não copiar**; sem fixture de nota da Clear; o layout da nota muda | Ideia registrada para um módulo de conciliação **separado do núcleo** (pendente) |
| Arthurgs27/analise-carteira-python | `Kpis.py` (`buscar_serie_bcb`, `calcular_analise`), `test_kpis.py` | CDI diário do Banco Central (série SGS 12) no lugar de uma constante; Sharpe sobre o excesso ao CDI; comprar e manter vs rebalanceamento | CDI real nos backtests | Alta | S | Sem licença; sem custos; carteira escolhida a dedo | Ideia adotada (série do BCB) |
| Robo Advisor (Sogang) | `Engine/Pipeline.py`, `Engine/Optimizer.py`, `Engine/Evaluation.py` | Alocação hierárquica; peso pelo inverso da volatilidade; Sortino, Calmar, CVaR | Carteira de ações e métricas melhores | Média | S/M | Mercado coreano; sem custos; "risk parity" ingênuo | Métricas adotadas; alocação registrada para a etapa de carteira |
| TradingAgents | `agents/schemas.py`, `agents/utils/rating.py`, `dataflows/market_data_validator.py`, `dataflows/date_window.py` | O LLM recebe só números calculados pelo sistema; saída estruturada; resposta inválida vira "revisar", nunca sinal; janelas de data sem informação do futuro | Uso seguro do Claude | Conceitual | S | No original, o LLM decide a operação | Ideias de proteção adotadas; LLM decidindo operações **rejeitado** |
| Kalshi-Quant-TeleBot | `telegram_ui/telegram_bot.js`, `src/settings_manager.py` | Catálogo de comandos; confirmação em dois passos; `/set` com lista fixa e faixas | Formato do bot de Telegram | Baixa | M | **Sem autorização de chat**, `.env` versionado, repete POST em caso de erro (ordem duplicada), mercado de previsão | Só o formato; adotamos o oposto em segurança |
| DASHBOARD_GERENCIADOR_OPERACOES | `src/lib/mt5.ts`, `src/lib/stats.ts`, `YearCalendar.svelte` | Mapa anual de resultado por mês; leitura do relatório HTML do MT5 (UTF-16LE) | Painel e uma fonte extra de conciliação | Média | S/M | Diário manual de forex; limites só de enfeite; backend vazio | Referência |
| KauaCastroBR8/RDII | `src/api_client.py`, `src/dashboard.py` | Cartões de carteira e gráfico de alocação | Pouco | Média | S | **Códigos do BCB errados** (432 = meta Selic, não CDI) | Referência |
| dadosb3-com | só `README.md` | Eventos societários, troca de ticker, deslistagem (dados sem viés de sobrevivência) | Universo histórico | Baixa | M | **Não é API oficial da B3** ("This is not our API"); autenticação e custo desconhecidos | Só referência |
| bot-mini-indice | `app_indice_dolar.py:448-607`, `bot_mini_indice.py:32-33` | Código do contrato vigente; arredondar ao tick (já temos os dois) | Nenhum novo | Baixa | — | **Acerto anunciado medido nos dados de treino**; usuário e senha no código | Rejeitado |
| Agente_B3 / InvAI | `bot.py:743-751`; `InvAI_bot.session` versionado | Nenhuma | — | — | — | Sem lista de chats autorizados; **sessão do Telegram, histórico e fotos vazados** no repositório | Rejeitados |

## Lições que viraram regra no nosso projeto

1. **Medir resultado só fora da amostra e com custos.** Três projetos anunciam acertos ou lucros medidos nos dados de treino ou sem custos.
2. **Telegram nunca envia ordem nem destrava o robô.** Comandos só de consulta, ou que reduzem risco, com lista de chats autorizados e confirmação de uso único.
3. **Nenhuma repetição automática de ordens** (o Kalshi repete POST quando dá erro).
4. **Nenhum aumento de posição contra o preço** (NewRobot).
5. **O LLM explica, não decide**; números sempre vêm do sistema (TradingAgents).
6. **Licença primeiro:** StockSharp (proprietária), COIR (AGPL) e os projetos sem licença não tiveram código copiado.

## Rompimento de suporte e resistência intradiário: testado e reprovado (08/11/2026)

Implementado (`LevelBreakoutStrategy`) a partir da ideia do FinSense de operar o dia pelos níveis, com três
referências clássicas no mesmo parâmetro: borda do intervalo de abertura, máxima/mínima do pregão anterior e
R1/S1 do pivô. Entrada só no rompimento (a barra anterior ainda estava do outro lado) e a favor da VWAP do dia.

WIN em 5 minutos, stop de 2 ATR e alvo de 2 stops, day trade:

| Referência | Dentro: retorno / CDI | Fora: retorno / CDI | Dentro: acerto | Fora: acerto |
|---|---|---|---|---|
| Intervalo de abertura | +12,56% / 6,91% | **−6,78%** / 2,64% | 42,2% | 31,4% |
| Máxima/mínima de ontem | +8,04% / 6,91% | −3,13% / 2,64% | 36,9% | 29,2% |
| Pivô R1/S1 | +4,39% / 6,91% | −1,54% / 2,64% | 34,9% | 30,7% |

**A ordem se inverte entre dentro e fora da amostra**: a referência que mais lucra no período de ajuste é a que
mais perde depois. Nenhuma das três vence o CDI fora da amostra, e no walk-forward de 4 janelas a estratégia
ficou em último entre as sete.

Com alvo de 2 stops o acerto de equilíbrio é 33,3%. Dentro da amostra o rompimento acerta 42,2% e fora 31,4%:
a estratégia inteira depende de dois pontos percentuais de acerto, e eles não sobreviveram ao período novo.

O filtro de ADX reduz o prejuízo (de −6,78% para −4,90%) porque corta entradas em mercado sem tendência, mas
não transforma vantagem negativa em positiva. A estratégia fica no catálogo, documentada e **não usada**.

## Comprar no suporte e vender na resistência, com alvo percentual (08/11/2026)

Pedido: "achou suporte, compra; deu 5%, sai. Achou resistência, entra vendido; deu 5%, sai", calibrando num
dia até chegar a 2%. Implementado em `LevelBounceStrategy` (o espelho do rompimento: aposta que o nível segura).

**O alvo de 5% não existe no WIN.** Nos 178 pregões da base, a amplitude média de um dia inteiro — da mínima à
máxima — é de **1,805%**. Só **1** pregão passou de 5%. Um alvo de 5% pede 2,8× o que o dia inteiro costuma andar.

Com stop de 5% o robô nem entra: a 170.645 pontos, 5% são 8.532 pontos = R$ 1.706 de risco por contrato, acima
do orçamento de 1% do capital (R$ 1.000). A conta dá 0,59 contrato e arredonda para zero.

Com stop viável de 0,3%, mantendo o alvo de 5%: em **1.345 operações nas três referências, o alvo foi atingido
1 vez**. Todo o resto sai no stop ou no encerramento do dia.

### A calibração até 2%

Calibrando em 26/10/2026 (o pregão de maior amplitude da base, 7,77%), **684 combinações** de referência, alvo,
stop e tolerância. Exatamente **uma** chegou a 2%: abertura, alvo 0,3%, stop 0,12%, tolerância 0,2% → **+2,05%**.

A mesma configuração em outros períodos:

| Período | Retorno | CDI | Fator de lucro |
|---|---|---|---|
| O dia em que foi calibrada | +2,05% | 0,05% | 1,19 |
| 22/08 a 25/10 (antes dele) | +1,78% | 2,17% | 0,98 |
| 28/10 a 06/11 (depois dele) | +1,24% | 0,31% | 0,97 |
| 23/02 a 21/08 | **−7,52%** | 6,91% | 0,89 |
| Os 178 pregões | **−5,27%** | 9,78% | 0,93 |

O fator de lucro fica **abaixo de 1 em todas as janelas** fora do dia calibrado: as perdas brutas superam os
ganhos brutos. No período novo inteiro, dos R$ 3.130 de resultado, R$ 2.612 são CDI sobre o caixa; a operação
rendeu R$ 518 e pagou R$ 2.160 de custos.

Conclusão: dá para calibrar até bater a meta em um dia, mas a configuração encontrada é a forma daquele dia,
não uma vantagem. A estratégia fica no catálogo **sem uso**.

## Trocar o que a IA tenta prever (08/11/2026)

O rótulo era "a operação deu lucro líquido". Ele junta na mesma resposta o stop, o alvo e o encerramento do
pregão: uma operação zerada no fim do dia com um centavo de lucro contava igual a um alvo atingido. E não é a
pergunta que um filtro de entradas precisa responder.

Rótulo novo (`LearningTarget.ExcursaoFavoravel`): **a excursão favorável superou a adversa** — o preço andou
mais a favor do que contra antes de sair. Usa o MAE/MFE que a Fase 5 já grava, vale para qualquer estratégia
(não depende de ter alvo) e não muda com os parâmetros de stop e alvo, que o treino mistura.

Treinando as mesmas estratégias, nos mesmos dados, com 49 ativos:

| Estratégia | Rótulo | AUC | Acerto sem → com filtro | Sinais mantidos | Sharpe sem → com |
|---|---|---|---|---|---|
| Cruzamento de médias | lucro | 0,434 | 34,9% → **24,0%** | **10,1%** | −0,36 → −0,10 |
| Cruzamento de médias | excursão | **0,501** | 69,9% → 69,6% | 88,3% | −0,36 → −0,36 |
| Rompimento de canal | lucro | 0,486 | 28,9% → **25,0%** | **2,4%** | −0,37 → −0,33 |
| Rompimento de canal | excursão | **0,506** | 60,8% → **62,0%** | 73,0% | −0,37 → −0,37 |
| Reversão à média | lucro | 0,506 | 59,4% → 59,7% | 96,4% | −0,74 → −0,72 |
| Reversão à média | excursão | **0,510** | 49,8% → **50,4%** | 51,3% | −0,74 → **−0,63** |

O rótulo antigo produzia filtros **destrutivos**: vetavam 90% a 98% dos sinais e ainda assim pioravam o acerto.
O novo mantém 51% a 88% dos sinais e não piora nada; em duas das três estratégias melhora um pouco.

**Mas nenhuma AUC chega a 0,55**, então nada é promovido — e com 830 a 2.253 operações de validação (contra 156
a 489 antes), o "0,50" agora é uma medida firme, não falta de amostra. Isso isola a causa: **o problema são as
variáveis, não o rótulo.** As 14 são todas de preço diário do próprio ativo.

O alvo `AlvoAntesDoStop` também foi implementado, mas não se aplica: as estratégias diárias não definem alvo,
então nenhuma operação sai como "alvo" e não há o que aprender. Fica disponível para estratégias com alvo.

O padrão passou a ser `ExcursaoFavoravel` (`Learning:Target` no appsettings).

## Modelos públicos de WIN/WDO: procurados, nenhum aproveitável (08/11/2026)

| Projeto | Commit | Licença | O que mede | Resultado do próprio autor |
|---|---|---|---|---|
| AlexPMendonca/lara-ml-trading | `ba3f319` | **sem licença** | XGBoost para WIN M5 via MT5 | **AUC 0,99 no treino, 0,53 no teste.** AUC isolada de cada variável entre 0,52 e 0,55; duas trocam de sinal entre treino e teste |
| ruiluucas/backtest-analysis | `3305de6` | sem licença | OLS: que condições precedem operação vencedora (WIN M5, 2020–2023) | **R² negativo (−0,206)** com divisão temporal; o 0,546 original vinha de `train_test_split` aleatório e não se reproduziu |

Dois esforços independentes, no mesmo ativo e tempo gráfico, chegaram a nenhum poder preditivo — e ambos
documentam isso com honestidade. O primeiro conclui: "as features atuais carregam pouca informação sobre o
resultado da operação". O segundo encontrou e corrigiu o mesmo vazamento de `train_test_split` que achamos no
`bot-mini-indice`. **Não há modelo pronto para reusar, e nenhum dos dois tem licença.**

O `lara-ml-trading` também faz a busca de filtros que nós fazemos: 3.969 combinações, a melhor transforma
−4.250 em +3.860 pontos **nos mesmos 10 dias em que foi escolhida, sem custos**. O próprio autor diz que com
tantas tentativas o resultado é esperado mesmo sem vantagem. É exatamente o que medimos na calibração de 2%.

## Variáveis novas e modelo em 5 minutos (08/11/2026)

`FeatureVector` passou de 14 para 19 variáveis: ADX, dia da semana, hora do pregão, distância da VWAP e
posição no intervalo de abertura. As quatro intradiárias ficam neutras em barra diária. A IA também passou a
poder treinar em barras de minutos (`timeframe` no treino), com os futuros no lugar das ações.

| | AUC diária (19 var.) | AUC em 5 min | Validação em 5 min |
|---|---|---|---|
| Cruzamento de médias | 0,501 | 0,568 | 174 |
| Rompimento de canal | **0,521** (era 0,506) | 0,519 | 198 |
| Reversão à média | 0,505 | 0,494 | 95 |
| EMA × SMA com VWAP | — | **0,719** | 144 |
| Rompimento de nível | — | 0,577 | 161 |
| Toque no nível | — | 0,595 | 168 |

**E aqui apareceu um defeito sério.** Com esses números, a política promoveu dois modelos. Mas 0,568 em 174
operações tem intervalo de confiança de 95% entre **0,48 e 0,66**: cruza o limiar de 0,55 e cruza o acaso.
A regra exigia apenas `MinValidationExamples = 15`, que é cego ao tamanho da amostra.

A política passou a exigir que o **piso do intervalo** supere o mínimo, não o valor medido. Com isso os dois
foram recusados, e os que já estavam ativos foram aposentados. Também foi criado o endpoint de aposentar um
modelo por decisão humana, que não existia (havia só reativar).

O único com AUC estatisticamente sólida é o **EMA × SMA com VWAP: 0,719 em 144 operações, piso 0,63**. Ele é
recusado por outro motivo — filtraria 83% dos sinais. É a única pista real até agora e merece mais dados.

## Mais histórico e o veredito sobre o EMA × VWAP (08/11/2026)

Histórico intradiário de WIN e WDO ampliado de 178 para **802 pregões** (ago/2023 a nov/2026). Retreinando
tudo em 5 minutos, com 4,5× mais dados:

| Estratégia | AUC com 178 pregões | AUC com 802 | Validação | Veredito |
|---|---|---|---|---|
| EMA × SMA com VWAP | 0,719 (144 op.) | **0,649** (642 op.) | piso 0,605 | **sobreviveu** |
| Rompimento de nível | 0,577 | 0,594 (719 op.) | piso 0,551 | no limite |
| Toque no nível | 0,595 | 0,580 (784 op.) | piso 0,539 | abaixo do limiar |
| Cruzamento de médias | 0,568 | **0,515** (766 op.) | — | **era ruído** |
| Rompimento de canal | 0,519 | **0,502** (908 op.) | — | **era ruído** |

As duas que a política chegou a promover por engano desabaram com mais dados, exatamente como o intervalo de
confiança previa. O EMA × VWAP caiu de 0,719 para 0,649 mas o **piso subiu de 0,63 para 0,605 com 4,5× mais
operações**: é sinal de verdade, o primeiro de toda a investigação.

### Mas o que a IA aprendeu foi "não opere"

Afrouxando `MinKeptPercent` para 10% só para medir, o modelo é promovido e filtra 86,6% dos sinais. WIN M5,
no período que o modelo não viu:

| | Retorno | CDI | Operações | Fator de lucro | Sharpe | Queda máx |
|---|---|---|---|---|---|---|
| Sem a IA | 2,65% | 9,78% | 539 | 0,61 | −5,90 | 1,00% |
| **Com a IA** | **9,07%** | 9,78% | **75** | 0,72 | −1,62 | 0,08% |
| **Só CDI, sem operar** | **9,78%** | — | 0 | — | — | 0 |

O filtro mais que triplica o retorno e corta a queda máxima de 1,00% para 0,08%. Mas decompondo os 9,07%:
**R$ 9.758 vieram do CDI sobre o caixa e a operação perdeu R$ 689**. A exposição cai para 0,34%.

O fator de lucro sobe de 0,61 para 0,72 — continua **abaixo de 1**: mesmo os 13,4% de sinais que a IA aprova
perdem dinheiro. Para cada R$ 1,00 ganho, R$ 1,39 perdido.

**A IA funciona e o que ela descobriu é que essa estratégia não deve ser operada.** O ganho dela vem de fazer
o robô operar menos, não de operar melhor — e o limite desse raciocínio é não operar, que rende os 9,78% do
CDI e ganha das duas colunas. O modelo foi aposentado e `MinKeptPercent` continua em 20%.

## O diagnóstico que fecha a pesquisa: não há vantagem bruta (08/11/2026)

Hipótese testada: as estratégias perdem por excesso de custo, não por falta de vantagem. Se fosse verdade,
zerar os custos deixaria o fator de lucro acima de 1 e a solução seria operar menos e maior.

WIN em 5 minutos, 802 pregões, day trade, as seis estratégias:

| Estratégia | Fator de lucro COM custo | **Fator de lucro SEM custo** | Operações |
|---|---|---|---|
| Cruzamento de médias | 0,95 | **1,03** | 1.144 |
| Toque no nível | 0,95 | **1,01** | 2.420 |
| Rompimento de canal | 0,95 | **1,01** | 1.572 |
| Reversão à média | 0,81 | **1,00** | 4.913 |
| Rompimento de nível | 0,91 | **0,96** | 1.576 |
| EMA × SMA com VWAP | 0,68 | **0,86** | 2.340 |

**A hipótese está errada.** Mesmo sem pagar nada — sem corretagem, sem emolumentos, sem slippage — nenhuma
passa de 1,03, e duas perdem. Fator de lucro 1,00 significa ganho bruto igual à perda bruta: nenhuma vantagem.

O custo não é a causa; é o que transforma um empate em prejuízo. Não adianta operar menos, operar maior,
escolher outro alvo ou outro stop: **as regras de entrada não extraem nada do mercado neste tempo gráfico.**

### Correção do dimensionamento

Na mesma apuração ficou claro que o `PositionSizer` calculava a perda planejada só como distância até o stop
vezes o valor do ponto, sem slippage nem taxas. A perda real num stop era maior que o risco autorizado.

Corrigido: a perda por unidade passa a incluir o slippage de execução e as taxas de ida e volta, e a
corretagem fixa sai do orçamento antes da divisão. No WIN com stop de 100 pontos, o tamanho cai de 50 para 45
contratos a cada R$ 1.000 de risco.

Nos backtests de WIN os números **não mudaram**, porque o teto de 2 contratos futuros é menor que os dois
resultados: `min(50, 2) = min(45, 2) = 2`. A correção vale para ações, onde não há teto de unidades, e passa a
valer no WIN quando o teto subir. Confirma também o que já havíamos notado: nesse tamanho de conta, os limites
percentuais são decorativos e quem segura o risco é o teto de contratos.

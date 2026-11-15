# Proteção da posição aberta e teto de risco agregado

Trazido do `copy-exness` (o projeto de replicação MT5 deste mesmo autor) e adaptado ao Robô B3.
Lá a regra foi medida em conta demo; aqui ela foi **remedida** no histórico próprio, e o resultado
mudou o padrão. Este documento guarda os dois: o que a regra faz e o que ela paga.

> **A proteção vem DESLIGADA** (`Backtest:Protection:Mode = "Off"`). A máquina está pronta, testada
> e sobe trocando um parâmetro — mas a medição não sustenta ligá-la por padrão, e o projeto irmão
> (InvestBot) mediu trailing stop no histórico dele e o **recusou**. Os números estão na seção
> "O que a proteção paga, medido". O teto de risco agregado, que é a outra metade deste documento,
> **está ligado** — ele é limite de risco, não aposta de retorno.

## O problema que a regra resolve

No `copy-exness`, 51 operações liquidadas entre 09/11 e 13/11/2026 deram:

| | valor | em R |
|---|---|---|
| perda média | −173,34 | **−1,00 R** |
| ganho médio | +84,19 | **+0,49 R** |
| acerto | 70,6% | |
| profit factor | 1,17 | |

Acerto de 70% e profit factor de 1,17 ao mesmo tempo só acontecem por um motivo: o alvo ficava em
meio R. Cortava o ganho pela metade e deixava a perda correr inteira. **Não era o sinal, era o
alvo.** A correção não exige acertar mais — exige que o ganho médio passe de 1 R, e é isso que um
stop que sobe junto com o preço faz: tira o teto do ganho e sobe o piso da perda.

No Robô B3 o buraco era parecido, mas de outro tipo. Só `sma-cross` e `donchian-breakout`
recalculavam o stop a cada barra; `ema-vwap`, `level-breakout`, `level-bounce` e
`dunnigan-pullback` devolviam `new StrategySignal(position.Direction)` sem stop nenhum, ou seja: **o
stop ficava onde nasceu até o fim da operação.** E `buy-and-hold` nunca teve stop.

## Como funciona

`RoboB3.Domain/Risk/ProtectionPolicy.cs` — pura, sem I/O e sem relógio, para cada regra ser
conferida com número na mão. Parâmetros em `ProtectionSettings`, versionados
(`protecao-trailing-1`) e gravados na posição, porque mudar um parâmetro hoje não pode mover o stop
de uma posição aberta ontem sem o extrato explicar por quê.

| parâmetro | padrão | de onde saiu |
|---|---|---|
| modo da distância | `Atr` | o projeto lê candle; o `copy-exness` não lia e por isso usava percentual |
| distância | 2 × ATR(14) | ponto de partida do `copy-exness`, em ATR |
| ativação | 1 R de avanço | R é a distância da entrada ao stop **inicial aceito** |
| passo mínimo | 0,125 da distância | cada alteração é uma requisição; ajuste de centavo só gasta cota |
| empate | **desligado** | medido (seção abaixo) — ligado, derruba o acerto sem melhorar a expectativa |
| a regra inteira | **desligada** | medido (seção abaixo) — a diferença de expectativa não passa da margem de erro |
| alvo móvel | não implementado | ver "o que ficou de fora" |
| realização parcial | não implementada | ver "o que ficou de fora" |

Três invariantes que valem sempre:

- **Catraca.** Candidato pior que o stop atual é descartado, nunca aplicado. Nem volatilidade
  crescente (ATR subindo) afrouxa proteção já instalada.
- **Arredondamento para fora.** O stop vai para o tick mais distante do preço
  (`InstrumentSpec.RoundToTickAwayFrom`). Para o lado de dentro ele ficaria mais apertado do que a
  fórmula pediu, e no WIN um tick são 5 pontos.
- **Nunca grudado no preço.** Candidato do lado errado do preço executaria na hora; a proteção que
  já está instalada vale mais.

Posição **sem** stop inicial (`buy-and-hold`) usa a distância de acompanhamento como régua no lugar
do R: depois de andar uma distância a favor, ela ganha proteção em vez de ficar descoberta para
sempre.

### No backtest e no robô, a mesma regra

`BacktestEngine.ApplyProtection` roda logo depois de `Track(bar)`, usando o extremo **desta** barra —
e o stop novo só vale da barra seguinte em diante. Se valesse já na própria barra, a mínima dela
executaria um stop que ainda não existia quando ela começou (coberto por
`BacktestProtectionTests.A_protecao_nao_usa_a_barra_que_ainda_nao_fechou`).

`PaperTradingService.ApplyProtection` decide em **barra fechada**, com o fechamento dela como preço,
exatamente como o backtest. Se aqui o gatilho fosse a cotação de cada ciclo, a mesma regra daria
resultados diferentes nos dois lugares e o backtest pararia de valer como evidência. Por isso
`PaperPosition.TrackBar` passou a registrar a excursão da barra fechada (máxima e mínima), e não só
as cotações amostradas — o que também conserta o MAE/MFE que vai para o diário e treina a IA.

Na mesma barra a estratégia e a proteção podem apertar o stop. As duas mexem só no livro, e a
corretora recebe **uma** alteração com o nível final (`FlushStopAsync`), com uma linha de auditoria
`stop.movido` dizendo de quanto para quanto e por quê.

### A catraca conta do stop instalado, não do que anotamos

`ProtectionPolicy.Reconcile`, chamado na conciliação de cada ciclo. Enquanto o robô é o único que
mexe na posição, o stop do livro e o da corretora são o mesmo número. Quando alguém mexe por fora —
mão no terminal, outra ferramenta, posição adotada depois de um reinício — eles divergem:

| situação | o que o robô faz |
|---|---|
| corretora **mais** protetiva | o livro adota o stop dela (`AdoptBrokerStop`) e passa a contar dele. Sem isto, a fórmula aprovaria como "melhora" um stop que na corretora é pior: a invariante valeria na nossa contabilidade, não onde o dinheiro está |
| corretora **mais frouxa** | reinstala o stop do livro **antes** de arrastar qualquer coisa, e audita o valor afrouxado |
| diferença abaixo de meio tick | ruído de arredondamento; nada é feito |
| sem stop na corretora, mas com stop no livro | tenta instalar; enquanto não houver, a posição está protegida só pelo stop que o robô vigia, que depende do processo no ar |
| sem stop nos dois lados | não é divergência: é posição que nasceu sem stop (`buy-and-hold`). Tratar como anomalia encheria o log a cada ciclo |

O stop afrouxado **não** encerra a posição se a corretora recusar a correção: ali ainda existe
proteção instalada, e encerrar seria trocar prejuízo limitado por prejuízo certo.

## Teto de risco agregado e a trava da correlação

Dois limites novos em `RiskLimits`, aplicados por `RiskManager.FindAggregateRiskBreaches`:

- **`MaxAggregateRiskPercent`** (padrão 3%): soma do risco **ATUAL** de todas as posições abertas —
  a distância de cada preço até o seu stop, não o risco inicial. Conforme o stop sobe, a posição
  para de pesar no orçamento, e com o stop acima da entrada ela pesa zero. Medido pelo inicial, o
  teto bloquearia entrada nova por causa de posição que já não arrisca nada. O 3% conversa com a
  perda diária de 2%: duas posições no stop já encostam no limite do dia.
- **`MaxCorrelatedRiskPercent`** (padrão 60% do agregado): quanto um mesmo par (ativo, direção) pode
  ocupar. É a trava da correlação — três compras de WIN não são três riscos independentes, são a
  mesma aposta três vezes, e um único movimento contrário acerta todas.

**Limitações declaradas destes tetos:**

1. Eles medem risco **até o stop**. Posição que nunca teve stop (`buy-and-hold`) não ocupa esse
   orçamento; quem a contém são a exposição por ativo, o teto de contratos futuros, a perda diária e
   o drawdown. Misturar as duas coisas desligaria o "comprar e segurar" sem dizer.
2. Posição que **nasceu com stop e está sem** é outra coisa: o risco deixou de ser medível, e aí
   entradas novas ficam bloqueadas até haver stop. Risco que era medido e deixou de ser não vale
   zero.
3. No backtest de um ativo o teto agregado fica **desligado** (`BacktestService.BuildSettingsAsync`):
   com uma posição por vez não há o que somar. Quem aplica esse teto é o robô, com várias alocações
   no ar. Isto é uma diferença real entre backtest e robô, e está dita aqui de propósito.
4. Ordem que só **reduz** posição nunca é bloqueada, por nenhum destes limites — a invariante do
   projeto continua valendo.

## O que a proteção paga, medido

`dotnet run --project src/RoboB3.Api -- comparar-protecao <ativo> <tempo> <dias>` roda a mesma
estratégia, nos mesmos dados, com os mesmos custos e o mesmo risco por operação, mudando só a regra.

Medido em 15/11/2026 sobre as 90.000 barras M5 de cada ativo no banco
(16/11/2023 a 15/11/2026), day trade ligado, custos de 0,03% + R$ 0,50/contrato e 1 tick de
slippage. Expectativa em reais por operação, com a margem de 95%.

### WIN M5

| estratégia | proteção | operações | acerto | ganho médio | perda média | expectativa/op (±95%) | profit factor | drawdown |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| ema-vwap | sem | 2331 | 28,5% | 75,52 | −43,97 | −9,93 ± 2,19 | 0,68 | 0,9% |
| ema-vwap | com | 2335 | 27,7% | 75,11 | −42,78 | −10,16 ± 2,15 | 0,67 | 0,9% |
| level-breakout | sem | 1561 | 33,8% | 265,03 | −148,74 | −9,05 ± 11,05 | 0,91 | 6,1% |
| level-breakout | com | 1662 | 38,4% | 194,22 | −131,48 | −6,45 ± 9,45 | 0,92 | 4,6% |
| level-bounce | sem | 2408 | 39,6% | 263,50 | −181,76 | −5,36 ± 9,75 | 0,95 | 4,5% |
| level-bounce | com | 2800 | 44,1% | 205,23 | −172,62 | −6,10 ± 8,24 | 0,94 | 4,7% |
| dunnigan-pullback | sem | 1101 | 28,0% | 146,66 | −80,73 | −17,12 ± 7,60 | 0,71 | 2,3% |
| dunnigan-pullback | com | 1129 | 28,6% | 129,17 | −75,34 | −16,83 ± 6,86 | 0,69 | 2,4% |

### WDO M5

| estratégia | proteção | operações | acerto | ganho médio | perda média | expectativa/op (±95%) | profit factor | drawdown |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| ema-vwap | sem | 699 | 48,9% | 218,63 | −208,03 | +0,72 ± 23,02 | 1,01 | 5,6% |
| ema-vwap | com | 705 | 49,1% | 212,82 | −209,72 | −2,35 ± 21,90 | 0,98 | 6,1% |
| level-breakout | sem | 1254 | 32,2% | 363,52 | −213,55 | −27,64 ± 16,44 | 0,81 | 15,0% |
| level-breakout | com | 1607 | 35,7% | 244,75 | −178,51 | −27,59 ± 11,89 | 0,76 | 14,9% |
| level-bounce | sem | 1694 | 40,6% | 395,19 | −306,20 | −21,75 ± 18,13 | 0,88 | 11,7% |
| level-bounce | com | 774 | 44,4% | 296,17 | −292,67 | −30,97 ± 23,15 | 0,81 | 15,1% |
| dunnigan-pullback | sem | 703 | 24,2% | 240,76 | −121,72 | −34,06 ± 13,47 | 0,63 | 2,7% |
| dunnigan-pullback | com | 714 | 24,1% | 227,19 | −115,30 | −32,80 ± 12,84 | 0,63 | 2,1% |

### O que estes números dizem, e o que não dizem

**O que a regra faz, e faz sempre:** a **perda média cai em todos os oito casos** — é mecânico e era
o objetivo. O acerto sobe em 5 dos 8. No `level-breakout` do WIN o drawdown cai de 6,1% para 4,6%.

**O que ela não faz:** nenhuma diferença de expectativa sobrevive à margem de 95%. O melhor caso
(`level-breakout` WIN, −9,05 ± 11,05 → −6,45 ± 9,45) tem intervalos que se sobrepõem inteiros. E,
acima de tudo: **nenhuma estratégia tem expectativa positiva, com ou sem proteção.** Todos os profit
factors continuam abaixo de 1. O único número positivo da tabela (`ema-vwap` WDO, +0,72 ± 23,02) é
ruído de uma margem 30 vezes maior que ele.

A coluna "retorno" do comando é enganosa e por isso não está nas tabelas acima: o backtest credita
CDI no caixa parado, então uma estratégia que perde dinheiro no bruto ainda termina com retorno
positivo. O que decide é a expectativa por operação e o profit factor.

**Cuidado de leitura:** as amostras não são pareadas. Com a proteção, as operações mudam — saídas
mais cedo liberam reentradas, e o número de operações muda (no `level-bounce` do WDO caiu de 1.694
para 774). Comparar "o mesmo trade com e sem" não é possível; o que se compara são duas populações.

**O precedente do projeto irmão.** O InvestBot mediu trailing stop no histórico dele e **recusou**:
subia o acerto de 23,2% para 33,3% e derrubava o resultado **44% fora da amostra** — vendia a cauda
para comprar acerto (`docs/referencias.md`). A medição daqui reproduz exatamente esse mecanismo:
perda média menor, ganho médio menor, acerto maior. A diferença é que aqui o efeito líquido ficou
dentro do ruído em vez de claramente negativo — e no WDO o `level-breakout` foi de +2,0% para −8,0%
de retorno, que é o mesmo sinal de alerta.

**Conclusão honesta, e o padrão que ela define:** a máquina de subir o stop está pronta, testada, e
**desligada por padrão**. Ligá-la é trocar um parâmetro, e deve ser decisão com evidência por
estratégia — não um padrão. Ela reduz perdas e não cria vantagem; nada aqui autoriza operar essas
estratégias. É a mesma conclusão a que o projeto chegou em 08/11/2026 na medição de sobreajuste.

### Por que o empate vem desligado

Medido no WIN M5, nas mesmas 3 anos, isolando as duas metades da regra:

| configuração | ema-vwap | level-breakout | level-bounce | dunnigan |
|---|---:|---:|---:|---:|
| nenhuma proteção | −9,93 | −9,05 | −5,36 | −17,12 |
| só empate em 1 R | −10,03 | −8,29 | −6,20 | −16,18 |
| só acompanhamento | −10,16 | **−6,45** | −6,10 | −16,83 |
| as duas | −10,00 | −6,81 | −5,93 | −16,65 |

O empate em 1 R derruba o acerto em 6 a 8 pontos percentuais (`ema-vwap`: 28,5% → 22,5%;
`dunnigan`: 28,0% → 21,0%) sem melhorar a expectativa. A razão é geométrica: essas estratégias têm
alvo curto, e um stop no empate executa antes do alvo com frequência. Fica como parâmetro
(`BreakevenAtR`) para ser medido de novo em estratégias de alvo longo, não como padrão.

## Como ligar, desligar e voltar atrás

Tudo em `Backtest:Protection`, na configuração da API **e** dos workers — o mesmo objeto alimenta o
backtest e o robô de propósito. Se a regra fosse configurada em dois lugares, o backtest deixaria
de reproduzir o robô.

Ligar é trocar `Mode` de `"Off"` para `"Atr"`: os outros valores já são o conjunto medido.

```jsonc
"Backtest": {
  "Protection": {
    "Mode": "Off",          // "Atr" liga o acompanhamento medido
    "ActivateAtR": 1,
    "AtrMultiple": 2,
    "AtrPeriod": 14,
    "MinStepFraction": 0.125,
    "BreakevenAtR": null,   // número liga o empate
    "CoverCostsAtBreakeven": true
  }
}
```

Sem override na linha de comando, o comando mede a coluna "com" usando o conjunto candidato
(`ProtectionSettings.Candidate`), independente de a proteção estar ligada ou não na configuração —
um comparador em que as duas colunas são iguais não compara nada. Para medir outra variação:

```powershell
dotnet run --project src/RoboB3.Api -- comparar-protecao WIN M5 1095 --Backtest:Protection:Mode=Off
dotnet run --project src/RoboB3.Api -- comparar-protecao WIN M5 1095 --Backtest:Protection:BreakevenAtR=1
```

**Desligar por completo** (o padrão): `"Mode": "Off"` com `"BreakevenAtR": null`. Se estava ligada e
foi desligada, o que **não** acontece, e é de propósito: posições já abertas continuam com o stop que a corretora aceitou. Nada é afrouxado nem
encerrado — desligar uma regra não é motivo para mexer em dinheiro que já está no mercado.

**Desfazer o schema:** a migração `AddProtectionAndAggregateRisk` só **acrescenta** quatro colunas
(`RiskSettings.MaxAggregateRiskPercent`, `RiskSettings.MaxCorrelatedRiskPercent`,
`PaperPositions.RiskPerUnit`, `PaperPositions.ProtectionVersion`). O `Down` as derruba e nenhum dado
histórico é perdido.

```powershell
dotnet ef database update AddArmedEntryStop --project src/RoboB3.Infrastructure --startup-project src/RoboB3.Api
```

Posições abertas antes da migração ficam com `RiskPerUnit = 0`; para elas a política usa a distância
de acompanhamento como régua, como qualquer posição sem stop inicial.

## O que ficou de fora, e por quê

**Realização parcial em +1 R** (`parcial_em_r` no `copy-exness`, nunca implementada lá). É a forma
legítima de reduzir variância sem capar a cauda: fecha parte no lucro e deixa o resto correr sem
alvo. Ficou de fora porque exige três coisas que não são de uma linha: fechamento parcial no
`IOrderExecutor` e no `mt5-gateway`, `PaperPosition.Quantity` mutável com conciliação de volume
parcial contra a corretora (hoje volume divergente **trava** o robô, e com razão), e uma decisão
sobre métrica — uma saída parcial virando duas `BacktestTrade` distorce acerto e profit factor de
todo o histórico. É o próximo passo natural, não um detalhe.

**Alvo móvel em múltiplos de R** (`tp_dinamico_em_r`). Existe no `copy-exness` desligado. Um alvo que
só se afasta do preço quase nunca executa, por construção — o efeito prático fica muito perto de não
ter alvo. Sem hipótese que justifique medir, não entrou.

**Filtro de sentimento.** No `copy-exness` está desligado por falta de fonte legítima. Na B3 o
problema é o mesmo e não há fonte; não foi portado.

**Neutralização de depósitos e saques no limite diário** (`fluxo_liquido`). Lá importa porque a conta
recebe aporte. Aqui o livro do robô não tem depósito; no MT5 o dimensionamento já usa o menor entre
o livro e o patrimônio real da conta. Não foi portado — se um dia houver aporte durante o pregão,
este é o lugar para olhar.

# Sinais externos: verificar antes de seguir

Data: 09/11/2026.

Este documento cobre a camada de sinais de terceiros: o que foi construído, o que foi
deliberadamente **não** construído, e o que a pesquisa das fontes encontrou de fato.

## 1. A ordem das coisas

O pedido original era: ler canais de sinais, guardar, analisar, ranquear e aprender. A ordem
implementada é a inversa, de propósito.

Não existe hoje nenhuma fonte de sinais com resultado auditável verificado por nós. Construir o
coletor primeiro produziria um banco de mensagens sem nenhuma forma de saber se valem algo. O
**verificador** é que responde a essa pergunta — e ele funciona sobre os nossos próprios candles,
sem depender de acesso a canal nenhum. Por isso veio primeiro.

Coletor sem verificador é um robô seguindo estranhos. Verificador sem coletor é um medidor pronto
esperando a primeira fonte que valha a pena medir.

## 2. O que foi construído

Tudo em `RoboB3.Domain/Signals`, sem I/O, e por isso inteiramente testável.

### `SignalParser` — ler a mensagem, ou recusá-la

Lê o formato que os canais publicam (`COMPRA WIN / Entrada / Stop / Alvo 1 / Alvo 2`) e devolve um
sinal estruturado **ou o motivo de não haver sinal**. Nunca completa o que falta.

O problema real é o número escrito à brasileira. `158.500` no mini índice são cento e cinquenta e
oito mil e quinhentos pontos; `40.50` numa ação são quarenta reais e cinquenta centavos. A regra:

| escrita | decisão |
|---|---|
| tem vírgula | vírgula é decimal, ponto é milhar — sem ambiguidade |
| sem ponto | número direto |
| mais de um ponto | todos são milhar |
| um ponto, casas ≠ 3 | o ponto é decimal |
| um ponto, exatamente 3 casas | **decide o tick do ativo** |

No último caso, quem desempata é o tick: o mini índice anda de 5 em 5 pontos, então `158,5` não
existe e o ponto só pode ser milhar. Quando as **duas** leituras caem no tick — `40.500` numa ação
pode ser R$ 40,50 ou R$ 40.500, e ambas são múltiplos de um centavo — a mensagem é **recusada**.
Adivinhar aqui colocaria o stop mil vezes fora de lugar.

Recusas adicionais, todas com motivo gravado: sem ativo, sem direção, sem entrada, sem stop, sem
alvo, e **stop do lado errado da entrada** (numa compra, stop acima da entrada significa mensagem
truncada ou trocada; seguir adiante inverteria a proteção).

Cada sinal tem uma impressão digital pelo conteúdo, sem o horário: o mesmo sinal reenviado dez
minutos depois é reconhecido como o mesmo, não como um novo.

### `SignalVerifier` — reconstruir o que teria acontecido

Repassa o sinal barra a barra no nosso histórico. Três regras:

1. **Nada de informação futura.** Só barras que *começaram* depois da publicação. Uma barra já em
   curso pode ter tocado a entrada antes de o sinal existir, e contá-la transformaria em acerto um
   sinal publicado depois de o movimento acontecer. No diário, só do pregão seguinte — a mesma regra
   do robô, que decide no fechamento e executa na abertura.
2. **Stop e alvo na mesma barra contam como stop**, e a operação fica marcada como ambígua. É a
   convenção do `BacktestEngine`, para o número ser comparável. A leitura otimista faria de toda
   barra grande um acerto.
3. **Sinal não alcançado entra na conta como não executado**, não desaparece. Fonte que anuncia
   muito e é alcançada pouco tem resultado anunciado inflado, e a taxa de acionamento mostra isso.

Entrada e saída passam pelo `CostModel` existente: slippage em ticks e taxas por contrato saem do
resultado. O tamanho é 1 contrato de propósito — a nota de uma fonte não pode depender do nosso
patrimônio.

### `ProviderRanking` — a nota de 0 a 100

**Taxa de acerto tem peso zero.** Isso é decisão de projeto, não omissão. Uma fonte que acerta 80%
das vezes ganhando um quinto do risco e perdendo dois riscos quando erra destrói capital; uma que
acerta 36% com alvo distante multiplica. A taxa de acerto não distingue as duas, e premiá-la
premiaria a fonte errada. Há teste cobrindo exatamente esse par
(`Acerto_alto_com_expectativa_ruim_perde_para_acerto_baixo_com_alvo_distante`).

O que pontua:

| componente | peso | nota cheia em |
|---|---|---|
| expectativa em múltiplos do risco | 35 | +0,5R por operação |
| retorno por unidade de oscilação | 30 | 0,30 por operação |
| consistência (meses positivos) | 20 | todos positivos, com ≥ 6 meses |
| recuperação do pior mergulho | 15 | ganhar 3× o mergulho |

Duas travas sobre o total:

- **Encolhimento por amostra:** a nota é multiplicada por `n / (n + 30)`. Com 10 operações nenhuma
  fonte passa de um quarto da nota. Sem isso, três acertos em sequência valeriam 100.
- **Abaixo de 20 operações executadas não há nota** — `null`, não zero. "Ainda não se sabe" e "é
  ruim" são coisas diferentes, e o ranking manda quem não tem nota para o fim.

Somar resultado simulado com resultado de conta demo ou real **lança exceção**. São terrenos
diferentes (`ResultBasis`); o número da soma não descreveria nada.

### `MonteCarloSimulation` — a ordem das operações era sorte?

Fora da pasta de sinais, em `Domain/Backtesting`, porque serve a qualquer estratégia.

Um backtest entrega **um** caminho, e a ordem das operações nesse caminho é acidente. As mesmas
operações em outra sequência podem produzir um mergulho que estouraria o limite de perda — e aí o
robô teria sido desligado antes de chegar ao resultado final que o backtest mostra. Sorteando as
operações com reposição, mede-se: % de caminhos negativos, percentis 5/50/95 do retorno, mergulho
de p50/p95/pior, e probabilidade de passar do limite de ruína.

**O p95 do mergulho é o número que o limite de risco precisa aguentar** — não o do caminho único que
o backtest sorteou.

Gerador próprio (congruente linear), não `Random`, para o mesmo relatório sair igual em qualquer
versão do runtime. Um número de risco que muda sozinho entre execuções não serve para decidir nada.

**O que não mede:** supõe operações independentes e de mesma distribuição. Se a vantagem depende do
regime de mercado, a suposição é falsa e nenhuma quantidade de caminhos conserta. Mede sorte de
sequência, não risco de regime.

## 3. O que foi deliberadamente não construído

### Coleta automática de canais com Telethon

**Não implementado, por decisão.** Os Termos de Serviço da API do Telegram remetem a um documento
separado de *Content Licensing and AI Scraping*, e rastreadores de conformidade descrevem uma
proibição geral de coleta de dados aplicável a todos os usuários. A própria documentação do Telethon
instrui a cumprir os dois termos, e o descumprimento pode levar a banimento permanente da conta.

Automatizar uma conta de usuário para colher mensagens de canais de terceiros é, na melhor das
hipóteses, juridicamente nebuloso — e a conta em risco seria a sua.

**O caminho que resta, e que é limpo:** importação manual. Você está num canal, copia as mensagens e
as traz para o robô por arquivo ou colagem. São mensagens que você já recebeu, numa conversa de que
você já participa. O `SignalParser` não se importa com a origem do texto.

### Webhook do TradingView

Não implementado nesta rodada, mas é a integração **sancionada e documentada** pelo fornecedor, ao
contrário da anterior. Reusa o mesmo `ParsedSignal`. Fica como próximo passo natural, e precisa de
autenticação, idempotência e registro do horário de recebimento antes de qualquer coisa.

## 4. A pesquisa das fontes: o que foi achado de fato

O pedido era descobrir ao menos 30 candidatos **quando houver fontes verificáveis**. Essa condição
não foi atendida, e abaixo está o porquê, sem preenchimento de lista.

- **`contextoquant.com.br`, `hiloradar.com.br`, `diamonds.com.br`:** a busca não retornou **nada**
  sobre nenhum dos três domínios. Não sei o que são, quem opera nem se são regulados. Não cadastrei
  o que não pude verificar.
- **Resultado auditável:** não encontrei nenhum canal de sinais da B3 publicando histórico auditado
  por terceiro. Material promocional de canal não é comprovação de lucratividade, e foi isso que
  apareceu.
- **Regulação (relevante e pouco lembrado):** a Resolução CVM 20 trata como analista de valores
  mobiliários quem elabora relatórios de análise para divulgação a terceiros **em caráter
  profissional**, e exige credenciamento (CNPI, via entidade autorizada como a APIMEC), com
  habitualidade como indício. A CVM já esclareceu que influenciadores nesse enquadramento precisam
  de credenciamento. Vale conferir no texto consolidado da própria CVM.

  Para nós isto não é obstáculo legal — consumir é diferente de publicar. É **sinal de qualidade**:
  uma fonte que publica recomendação habitual sem credenciamento está operando irregularmente, e
  isso diz algo sobre o cuidado dela com o resto.

**Conclusão honesta:** a camada de verificação está pronta e testada. Nenhuma fonte foi cadastrada
porque nenhuma passou da primeira pergunta — existe e tem resultado conferível? Quando você trouxer
mensagens de um canal de que participa, o medidor responde em minutos.

## 5. Como isto se encaixa no que já sabemos

A medição de sobreajuste de 08/11/2026 ([referencias.md](referencias.md)) mostrou que, nas nossas
estratégias de preço no WIN M5, as duas que ganharam dinheiro são as duas com o pior PBO — ou seja,
a escolha de parâmetros que produziu o ganho não se repete. Não há vantagem demonstrada ali.

A camada de sinais externos **não** é uma segunda tentativa de achar vantagem por outro caminho. É o
mesmo ceticismo apontado para fora: antes de seguir qualquer fonte, reconstruir o que ela anunciou,
descontar custos, descontar o que o preço nunca alcançou, encolher pela amostra e só então atribuir
nota. O resultado mais provável é que as fontes também não tenham vantagem — e descobrir isso de
graça, no histórico, é exatamente o objetivo.

Nada disto autoriza operar. A conta real continua condicionada aos critérios da seção 4 do
[diagnostico.md](diagnostico.md).

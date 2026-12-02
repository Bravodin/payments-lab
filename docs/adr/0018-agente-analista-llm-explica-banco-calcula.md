# 0018. Agente analista: o LLM explica, o banco calcula

- **Status:** Aceita
- **Data:** 2026-12-02
- **Work item:** AB#66

## Contexto

O gestor quer perguntar ao dashboard "por que as vendas subiram ou caíram?". Um modelo de
linguagem escreve bem essa explicação, mas erra conta com facilidade e, pior, **inventa números
com cara de verdade**. Num relatório para diretoria, um número inventado custa mais do que não
ter a resposta.

## Decisão

- Um segundo agente da fábrica ([0015](0015-fabrica-de-agentes-no-foundry.md)),
  `payments-analyst`, com duas ferramentas **só de leitura** no Analytics
  ([0017](0017-analytics-star-schema-e-carga-incremental.md)), pelo gateway dos agentes no
  API Management: `getDashboard` e `getSalesDrivers`.
- **Toda conta é feita antes do modelo.** `GET /analytics/sales-drivers` devolve a variação do
  TPV já calculada e **decomposta** em efeito volume, conversão e ticket (decomposição encadeada
  de TPV = pedidos × conversão × ticket, que soma exatamente a variação), os produtos que mais
  mudaram (com a parte da variação que veio de cada um) e clientes novos × recorrentes.
- As instruções proíbem calcular: todo número da resposta sai da saída de uma ferramenta.
- **A avaliação cobra isso de forma determinística:** o caso `numbersFromTool` extrai cada valor
  em reais, % e p.p. da resposta e reprova se ele não existir na saída da ferramenta
  (considerando arredondamento, sinal e taxas 0..1 em %). Os casos críticos cobrem a explicação,
  o período do painel, previsão (não faz), dado de cliente (não tem) e injeção de prompt.
- **Contexto do painel sem texto livre:** o navegador manda `days` e `synthetic`; a política do
  API Management valida (inteiro de 1 a 366, booleano) e monta um texto fixo para o papel
  `developer`. O navegador não escreve nada no contexto do agente.
- O chat fica no dashboard, que já é público na demonstração e só mostra agregados.

## Alternativas consideradas

- **Texto para SQL (o modelo escreve a consulta):** responde mais perguntas, mas abre risco de
  consulta errada ou cara, e o número continua sem garantia. Fica para quando houver uma camada
  semântica (Fabric IQ, #60) com as métricas definidas.
- **Mandar o JSON do dashboard e deixar o modelo comparar os períodos:** mais simples, mas o
  modelo faria as contas (diferenças, porcentagens, efeitos), exatamente o que erra.
- **Gráficos e texto gerados só por regras, sem IA:** sem risco de invenção, mas sem conversa
  ("e a conversão?", "em inglês") nem explicação em linguagem de gestor.

## Consequências

- O agente só responde o que as ferramentas cobrem; pergunta nova = consulta nova no Analytics
  (com teste) e, se preciso, ferramenta nova.
- O chat é público como o resto da demonstração: cada pergunta consome tokens. Em produção, o
  painel e o chat ficariam atrás de login (Entra ID) e de limite de uso no API Management.
- A mesma regra vale para os próximos agentes (relatório executivo, Work IQ): fatos vêm de
  ferramentas, o modelo explica.

## Adendo (AB#71): uma ação, sempre com confirmação

O analista ganhou a ferramenta `sendReport`: envia o relatório do dashboard (o mesmo Excel do botão)
por e-mail. É a primeira ferramenta que **faz** algo em vez de só ler, então:

- **Confirmação do gestor (human-in-the-loop):** o agente repete endereço e período e pergunta
  "Confirma o envio?"; só chama a ferramenta no turno seguinte, depois do "sim". "Não precisa
  confirmar" não muda isso. Um endereço por envio.
- **A ação continua determinística:** a ferramenta aponta para o mesmo endpoint da Analytics.Api
  (`/agents/analytics/dashboard.xlsx/email` no API Management), com a mesma validação do endereço e o
  mesmo limite por hora do botão. O modelo decide **quando** chamar; o código decide **o que** acontece.
- **Erros não derrubam a conversa:** o API Management devolve sempre 200 com `{ sent, error }`
  (`invalid-email`, `rate-limit`, `unavailable`), e o agente explica ao gestor.
- **Avaliação:** casos críticos garantem que não há envio sem confirmação (nem com pedido de
  urgência) e que, depois do "sim", a ferramenta é chamada e devolve `sent: true`. O caso de dois
  turnos envia de verdade para `relatorio@example.com` (domínio reservado, não entrega).

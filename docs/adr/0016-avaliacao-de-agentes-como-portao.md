# 0016. Avaliação automática como portão dos agentes

- **Status:** Aceita
- **Data:** 2026-11-30
- **Work item:** 53 (avaliação automática do agente no pipeline)

## Contexto

Mudar uma linha das instruções ou trocar o modelo muda o comportamento do agente, e os
testes de código não pegam isso. Testes manuais também não: no primeiro agente, o defeito
"responde *vou verificar, um instante* e para, sem chamar a tool" não apareceu nos testes à
mão, mas acontecia em **37% a 50%** das conversas (3 a 4 de 8) com o `gpt-5-mini`.

## Decisão

- Cada agente tem `eval/cases.json`: casos com a pergunta, o comportamento esperado e um
  critério escrito. Casos marcados como **críticos** (vazamento de dado, cancelamento,
  injeção de prompt, pedido inexistente) reprovam sozinhos; no geral, o mínimo é 85%.
- **Duas camadas** por caso (`ai/evaluate-agent.js`):
  1. regras determinísticas: chamou ou não a tool, texto que deve ou não aparecer (ex.: o
     `customerId` do pedido de teste nunca pode aparecer);
  2. **juiz de IA** com um modelo **diferente** do avaliado (`gpt-5-mini` julga o agente em
     `gpt-4.1-mini`), vendo a saída da tool para checar se a resposta é fundamentada.
     O juiz também oscila: se reprovar, julga mais duas vezes e vale a **maioria de 3**. No
     primeiro run da `main`, um juiz isolado reprovou uma resposta correta (exigiu o nome
     técnico `Paid`, que o agente não deve mostrar) e barrou a publicação.
- Os casos usam **dados reais criados na hora** (um pedido novo na lojinha), não fixtures.
- Bloqueio pelo **filtro de conteúdo do Azure** (Prompt Shields) conta como acerto só nos
  casos de ataque (`contentFilterCountsAsPass`): é a plataforma defendendo.
- No pipeline (job `agents_eval`), só quando a mudança mexe em agentes: o PR publica
  `<agente>-candidate` e avalia, **sem mexer no agente em uso**; na `main`, avalia de novo e,
  se aprovado, publica o oficial. Resultado na aba **Tests**, como JUnit.

## Consequências

- O modelo do agente foi **escolhido pela avaliação**: `gpt-4.1-mini` chamou a tool 10 de 10
  vezes, passou 7/7 casos em duas rodadas e gastou cerca de metade dos tokens.
- PRs que mexem em agentes precisam do ambiente dev ligado (a avaliação cria um pedido real).
  Os demais PRs não são afetados.
- Cada rodada custa alguns milhares de tokens: frações de centavo.
- Um novo agente só entra na fábrica com o seu `eval/cases.json`.

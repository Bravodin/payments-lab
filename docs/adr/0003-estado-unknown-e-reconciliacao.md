# 0003. Estado Unknown e reconciliação com o provedor

- **Status:** Aceita
- **Data:** 2026-11-29
- **Work item:** AB#41

## Contexto

Quando a chamada ao provedor dá timeout ou erro, **não se sabe se a cobrança aconteceu**.
Marcar como `Failed` convida o cliente a pagar de novo (cobrança dupla); repetir a chamada
às cegas também pode cobrar duas vezes.

## Decisão

- `Processing` é gravado **antes** de chamar o provedor.
- Timeout ou erro: o pagamento vai para `Unknown`.
- Um worker de reconciliação consulta o provedor para pagamentos parados em `Processing`
  ou `Unknown` além de um prazo (5 min) e os resolve como `Paid` ou `Failed`.
- `NotFound` no provedor só vira `Failed` depois de 24 h da criação (a cobrança pode estar
  chegando atrasada).

## Alternativas consideradas

- **Marcar Failed no timeout:** simples, mas pode deixar cliente cobrado com pagamento recusado.
- **Repetir a cobrança automaticamente:** depende do provedor ser idempotente; sem isso, é
  cobrança dupla.

## Consequências

- Nenhum pagamento fica perdido, mesmo se o pod cair no meio.
- A Sales só recebe o resultado quando ele for final (ver [0005](0005-consumidores-idempotentes-e-dead-letter.md)).
- Com vários pods, a reconciliação usa concorrência otimista (`rowversion`) para não sobrescrever.

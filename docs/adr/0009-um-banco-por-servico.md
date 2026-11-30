# 0009. Um banco por serviço

- **Status:** Aceita
- **Data:** 2026-11-30
- **Work item:** AB#48

## Contexto

Sales e Payments têm regras e ciclos de mudança diferentes. Compartilhar tabelas
acoplaria os dois serviços pelo banco.

## Decisão

Cada API tem o seu banco (`Sales` e `Payments`), com migrations próprias. Nenhuma lê ou
escreve no banco da outra: a integração é só por mensagens ([0004](0004-outbox-transacional.md)).

## Alternativas consideradas

- **Banco compartilhado:** consultas simples entre domínios, mas mudanças de schema de um
  serviço quebram o outro.

## Consequências

- Serviços evoluem e fazem deploy de forma independente.
- Consistência entre eles é eventual: o pedido fica `PendingPayment` por alguns segundos.
- Relatórios que cruzam os dois domínios precisarão de outra solução.

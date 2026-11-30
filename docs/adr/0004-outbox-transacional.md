# 0004. Outbox transacional para publicar mensagens

- **Status:** Aceita
- **Data:** 2026-11-30
- **Work items:** AB#49, AB#50

## Contexto

Gravar no banco e publicar no Service Bus são duas operações sem transação comum
("dual write"). Se uma der certo e a outra não, aparece pedido sem pagamento ou mensagem
de pedido que não existe.

## Decisão

- A mensagem é gravada na tabela `OutboxMessages` **no mesmo `SaveChanges`** da mudança de
  estado (pedido criado, pagamento finalizado).
- Um worker publica as pendentes. Cada publicador reserva o seu lote com
  `UPDLOCK, READPAST` (vários pods não pegam a mesma mensagem).
- Falha no broker: a mensagem fica pendente, com espera que dobra a cada tentativa (até 5 min).
- O `MessageId` é o id da mensagem do outbox: um reenvio usa o mesmo id.

## Alternativas consideradas

- **Publicar direto depois de salvar:** perde mensagens se o pod cair entre as duas operações.
- **Transação distribuída:** não suportada entre Azure SQL e Service Bus.
- **Change Data Capture:** mais infraestrutura para operar.

## Consequências

- Garantia de **pelo menos uma entrega**: se o pod cair entre publicar e marcar como
  enviada, a mensagem sai de novo. Os consumidores precisam ser idempotentes ([0005](0005-consumidores-idempotentes-e-dead-letter.md)).
- Pequeno atraso (intervalo do worker, 1 s) entre a gravação e a publicação.
- A tabela cresce: mensagens publicadas precisarão de limpeza periódica.

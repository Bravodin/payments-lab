# 0005. Consumidores idempotentes e dead-letter

- **Status:** Aceita
- **Data:** 2026-11-30
- **Work item:** AB#50

## Contexto

Com outbox e Service Bus a entrega é "pelo menos uma vez": a mesma mensagem pode chegar
mais de uma vez. Algumas mensagens nunca vão funcionar (malformadas, dados inválidos) e não
podem travar a fila.

## Decisão

- A Payments processa `PaymentRequested` com **o mesmo fluxo do `POST /payments`**, usando a
  chave `order-<id>` da mensagem: repetição não cobra de novo.
- A Sales aplica o resultado só se o pedido estiver `PendingPayment`; se já estiver no
  estado do resultado, ignora.
- Separação entre regra e transporte: o handler devolve *Complete* ou *DeadLetter*;
  exceção significa erro passageiro.
  - malformada ou inválida: **dead-letter** imediata (motivo `Rejected`);
  - erro passageiro (ex.: banco fora): a mensagem volta para a fila; após 10 entregas, o
    Service Bus a manda para a dead-letter.
- A mensagem só sai da fila depois de processada (`AutoCompleteMessages = false`).

## Alternativas consideradas

- **Detecção de duplicadas do Service Bus:** ajuda, mas só numa janela de tempo e não cobre
  reprocessamento depois dela. A idempotência no consumidor é a garantia real.
- **Sessões e ordem garantida:** desnecessário, as mensagens são independentes entre si.

## Consequências

- O fluxo é seguro a entregas repetidas e a quedas no meio do processamento.
- Mensagens na dead-letter precisam de monitoramento e de um processo para reprocessar ou
  descartar (observabilidade, work item 51).

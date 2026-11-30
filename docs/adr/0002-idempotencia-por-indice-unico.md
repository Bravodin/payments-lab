# 0002. Idempotência garantida por índice único no banco

- **Status:** Aceita
- **Data:** 2026-11-29
- **Work items:** AB#39, AB#42

## Contexto

O cliente pode repetir um `POST /payments` (timeout, duplo clique, retentativa automática),
inclusive ao mesmo tempo e em pods diferentes. Cobrar duas vezes é o pior erro possível.

## Decisão

- Header `Idempotency-Key` obrigatório.
- **Índice único** em `IdempotencyKey`: o `INSERT` decide quem chegou primeiro. Quem perde
  recebe violação de chave e devolve o pagamento existente, sem chamar o provedor.
- Mesma chave com outro corpo: `422`.
- A mesma regra vale para pedidos na Sales e para mensagens (chave `order-<id>`).

## Alternativas consideradas

- **Consultar antes de inserir:** tem janela de corrida; duas requisições veem "não existe".
- **Lock em memória ou distribuído (Redis):** não protege entre pods (memória) ou adiciona
  outra peça para operar (Redis), quando o banco já resolve.

## Consequências

- A garantia vale para qualquer número de pods, sem coordenação extra.
- O tratamento da violação de chave depende do SQL Server (erros 2601/2627).
- Se o `INSERT` deu certo mas a resposta se perdeu e o EF repetiu, a linha é reconhecida
  pelo id como "nossa".

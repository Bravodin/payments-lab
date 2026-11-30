# 0013. Service Bus Basic com acesso só por identidade

- **Status:** Aceita
- **Data:** 2026-11-30
- **Work item:** Service Bus no Azure e Sales.Api no AKS

## Contexto

Banco e cofre ficam só na rede privada ([0007](0007-dados-so-pela-rede-privada.md)). Para o
Service Bus, private endpoint só existe no tier **Premium** (cerca de US$ 670/mês), muito acima
do orçamento do lab. As filas precisam de dead-letter, mas não de tópicos nem de sessões.

## Decisão

- Tier **Basic** (filas com dead-letter, cobrança por operação).
- Endpoint público, mas com **autenticação local desligada**: só identidades do Microsoft
  Entra conseguem enviar ou receber, sem connection string com chave.
- **Papéis por fila** (menor privilégio): a Sales só envia em `payment-requests` e só recebe
  de `payment-results`; a Payments, o contrário.
- TLS 1.2 mínimo.

## Alternativas consideradas

- **Premium com private endpoint:** isolamento de rede igual ao do SQL, por ~US$ 670/mês.
  É o caminho para produção com dados sensíveis.
- **Standard:** acrescenta tópicos e detecção de duplicadas, que não são necessários (a
  idempotência está no consumidor, [0005](0005-consumidores-idempotentes-e-dead-letter.md)).
- **Chave de acesso (SAS) no cluster:** reintroduz um segredo para vazar e rotacionar.

## Consequências

- Custo de centavos por mês no volume do lab.
- O namespace é alcançável pela internet, mas inútil sem uma identidade autorizada.
- Para usar o Service Bus Explorer no portal, a pessoa precisa de um papel de dados
  (ex.: *Azure Service Bus Data Owner*), já que a chave está desligada.

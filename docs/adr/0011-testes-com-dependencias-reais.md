# 0011. Testes com dependências reais (Testcontainers)

- **Status:** Aceita
- **Data:** 2026-11-29
- **Work items:** AB#42, AB#49, AB#50

## Contexto

As garantias principais (índice único, `rowversion`, `UPDLOCK/READPAST`, dead-letter)
dependem do comportamento real do SQL Server e do Service Bus. Bancos em memória e mocks
não reproduzem nada disso.

## Decisão

- Testes de integração sobem **SQL Server** e o **emulador do Service Bus** reais via
  Testcontainers, com as migrations do projeto aplicadas.
- Testes de concorrência simulam pods com várias instâncias da API no mesmo banco.
- Regras de negócio (estados, handlers, consumidores) também têm testes de unidade rápidos,
  sem containers.

## Alternativas consideradas

- **Provedor em memória do EF Core:** não aplica índice único nem `rowversion`; os testes
  passariam sem provar nada.
- **Banco compartilhado de testes:** frágil e depende de ambiente externo.

## Consequências

- Os testes provam o comportamento que roda em produção.
- Suíte mais lenta (2 a 3 minutos) e Docker obrigatório para rodá-la, inclusive no CI
  (agente `ubuntu-latest`).

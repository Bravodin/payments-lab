# 0008. Migrations por Job no cluster, antes da API

- **Status:** Aceita
- **Data:** 2026-11-29
- **Work item:** AB#46

## Contexto

O banco só aceita conexões de dentro da VNet, então o agente do pipeline não consegue
aplicar migrations. Aplicar na partida da API faria cada réplica tentar migrar e daria à API
permissão de alterar o schema.

## Decisão

- Imagem `payments-migrations` com o **migration bundle** do EF Core e o `sqlcmd`.
- A cada deploy, um **Job do Kubernetes** (identidade própria, administradora do banco via
  grupo) aplica as migrations e garante o usuário da API com `db_datareader`/`db_datawriter`.
- Só depois a API é atualizada. Se o Job falhar, o deploy para e a versão anterior continua.
- Em desenvolvimento local, a API aplica as migrations ao subir.

## Alternativas consideradas

- **Migrations na partida da API:** concorrência entre réplicas e API com permissão de DDL.
- **Agente self-hosted dentro da VNet:** mais uma máquina para manter só para isso.

## Consequências

- A API não pode alterar o schema.
- Migrations precisam ser compatíveis com a versão anterior da API (ela continua no ar
  durante o rolling update).

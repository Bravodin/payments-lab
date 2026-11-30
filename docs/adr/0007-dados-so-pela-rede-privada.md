# 0007. Dados só pela rede privada

- **Status:** Aceita
- **Data:** 2026-11-29
- **Work items:** AB#44, AB#47

## Contexto

Banco de pagamentos e cofre de segredos expostos à internet dependem só de autenticação
para não serem acessados.

## Decisão

- Azure SQL e Key Vault com **acesso público desligado**, acessíveis apenas por
  **private endpoint** na subnet `snet-private-endpoints`, com zonas de DNS privadas.
- Uma VNet por ambiente, com faixas que não se sobrepõem (10.10, 10.20, 10.30).

## Alternativas consideradas

- **Firewall com IPs permitidos:** frágil (IPs mudam) e ainda expõe o endpoint público.
- **Service endpoints:** o recurso continua com endereço público.

## Consequências

- Nem o administrador acessa os dados pela internet (testado).
- O pipeline não alcança o banco: migrations rodam dentro do cluster ([0008](0008-migrations-por-job-no-cluster.md)).
- Custo dos private endpoints (cerca de R$ 1,50/dia cada).

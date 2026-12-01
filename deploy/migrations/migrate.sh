#!/bin/sh
# Executado pelo Job de migrations dentro do AKS (identidade: payments-migrator,
# membro do grupo de administradores do SQL). Roda a cada deploy e é idempotente.
#   1. aplica as migrations pendentes (EF Core migration bundle)
#   2. garante o usuário da API no banco, só com leitura e escrita de dados
set -eu

: "${SQL_SERVER:?defina SQL_SERVER}"
: "${SQL_DATABASE:?defina SQL_DATABASE}"
: "${API_DB_USER:?defina API_DB_USER (nome da identidade da API)}"
: "${API_CLIENT_ID:?defina API_CLIENT_ID (client ID da identidade da API)}"

echo "==> Aplicando migrations em ${SQL_SERVER}/${SQL_DATABASE}"
# Active Directory Default: usa o token do Workload Identity injetado no pod.
/app/efbundle --connection "Server=tcp:${SQL_SERVER},1433;Database=${SQL_DATABASE};Authentication=Active Directory Default;Encrypt=True;Connect Timeout=60"

echo "==> Garantindo o usuário da API: ${API_DB_USER}"
sqlcmd \
  --server "tcp:${SQL_SERVER},1433" \
  --database-name "${SQL_DATABASE}" \
  --authentication-method ActiveDirectoryDefault \
  --exit-on-error \
  --variables "ApiUser=${API_DB_USER}" \
  --variables "ApiClientId=${API_CLIENT_ID}" \
  --input-file /app/grant-api-user.sql

# Opcional (Analytics, ADR 0017): leitura das fontes, só SELECT nas tabelas listadas.
#   SOURCE_GRANTS="Sales=dbo.Orders,dbo.OrderItems Payments=dbo.Payments"
for grant in ${SOURCE_GRANTS:-}; do
  database="${grant%%=*}"
  tables="${grant#*=}"
  echo "==> Leitura de ${database} para ${API_DB_USER}: ${tables}"
  sqlcmd \
    --server "tcp:${SQL_SERVER},1433" \
    --database-name "${database}" \
    --authentication-method ActiveDirectoryDefault \
    --exit-on-error \
    --variables "ApiUser=${API_DB_USER}" \
    --variables "ApiClientId=${API_CLIENT_ID}" \
    --variables "Tables=${tables}" \
    --input-file /app/grant-source-reader.sql
done

echo "==> Concluído"

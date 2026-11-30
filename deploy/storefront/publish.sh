#!/usr/bin/env bash
# Publica a lojinha (storefront/) no Azure Static Web Apps do ambiente.
#   deploy/storefront/publish.sh <dev|qa|prod>
# Requer: az (logado), node/npx.
# Nada fica guardado: o endereço da API e o token de deploy são lidos do Azure na hora.
set -euo pipefail

ENVIRONMENT="${1:?uso: publish.sh <ambiente>}"
RESOURCE_GROUP="rg-payments-${ENVIRONMENT}"
SITE="swa-payments-${ENVIRONMENT}-storefront"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"

az_value() {
  local out
  for _ in 1 2 3 4 5; do
    if out="$(az "$@" --output tsv 2>/dev/null)" && [ -n "$out" ]; then echo "$out"; return 0; fi
    sleep 5
  done
  echo "Não foi possível ler: az $*" >&2
  return 1
}

APIM_NAME="$(az_value resource list -g "$RESOURCE_GROUP" --resource-type Microsoft.ApiManagement/service --query '[0].name')"
API_URL="https://${APIM_NAME}.azure-api.net/api"
TOKEN="$(az_value staticwebapp secrets list -n "$SITE" -g "$RESOURCE_GROUP" --query properties.apiKey)"
SITE_URL="https://$(az_value staticwebapp show -n "$SITE" -g "$RESOURCE_GROUP" --query defaultHostname)"

# Cópia temporária com o config.js do ambiente (o do repositório fica vazio).
STAGING="$(mktemp -d)"
trap 'rm -rf "$STAGING"' EXIT
cp -R "$ROOT/storefront/." "$STAGING/"
printf '// Gerado no deploy: endereço da API no API Management.\nwindow.PAYMENTS_LAB_CONFIG = { apiBaseUrl: "%s" };\n' "$API_URL" > "$STAGING/config.js"

echo "==> Publicando a lojinha em $SITE_URL (API: $API_URL)"
npx --yes @azure/static-web-apps-cli@2 deploy "$STAGING" \
  --deployment-token "$TOKEN" \
  --env production \
  --no-use-keychain

echo "==> Lojinha no ar: $SITE_URL"

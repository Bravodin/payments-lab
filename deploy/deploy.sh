#!/usr/bin/env bash
# Deploy da Payments.Api num ambiente: migrations primeiro, depois a API.
#   deploy/deploy.sh <dev|qa|prod> <tag da imagem (commit)>
# Requer: az (logado), kubectl, envsubst.
set -euo pipefail

ENVIRONMENT="${1:?uso: deploy.sh <ambiente> <tag>}"
IMAGE_TAG="${2:?uso: deploy.sh <ambiente> <tag>}"

WORKLOAD=payments
RESOURCE_GROUP="rg-${WORKLOAD}-${ENVIRONMENT}"
SHARED_RESOURCE_GROUP="rg-${WORKLOAD}-shared"
AKS_NAME="aks-${WORKLOAD}-${ENVIRONMENT}"
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"

log() { echo "==> $*"; }

# Lê um valor com o az, com novas tentativas. Valor vazio é erro: um manifest
# com campo vazio (ex.: imagem sem registry) falharia de forma confusa depois.
az_value() {
  local out
  for _ in 1 2 3 4 5; do
    if out="$(az "$@" --output tsv 2>/dev/null)" && [ -n "$out" ]; then
      echo "$out"
      return 0
    fi
    sleep 5
  done
  echo "##vso[task.logissue type=error]Não foi possível ler: az $*" >&2
  return 1
}

if ! az aks show --resource-group "$RESOURCE_GROUP" --name "$AKS_NAME" --output none 2>/dev/null; then
  # Ambiente não provisionado (ou derrubado): não é erro do deploy.
  echo "##vso[task.logissue type=warning]Ambiente ${ENVIRONMENT} sem cluster (${AKS_NAME}). Deploy ignorado."
  exit 0
fi

log "Lendo os valores do ambiente ${ENVIRONMENT}"
# Atribuição e export separados: "export X=$(cmd)" esconderia a falha do comando.
NAMESPACE=payments
SQL_DATABASE=Payments
API_DB_USER="id-${WORKLOAD}-${ENVIRONMENT}-api"
ACR_LOGIN_SERVER="$(az_value acr list -g "$SHARED_RESOURCE_GROUP" --query '[0].loginServer')"
SQL_SERVER="$(az_value sql server list -g "$RESOURCE_GROUP" --query '[0].fullyQualifiedDomainName')"
API_CLIENT_ID="$(az_value identity show -g "$RESOURCE_GROUP" -n "$API_DB_USER" --query clientId)"
MIGRATOR_CLIENT_ID="$(az_value identity show -g "$SHARED_RESOURCE_GROUP" -n "id-${WORKLOAD}-sql-migrator-${ENVIRONMENT}" --query clientId)"
KEY_VAULT_URI="$(az_value keyvault list -g "$RESOURCE_GROUP" --query "[0].properties.vaultUri")"
# Não é segredo: o Application Insights só aceita telemetria autenticada pelo Entra.
APPLICATIONINSIGHTS_CONNECTION_STRING="$(az_value resource show -g "$RESOURCE_GROUP" -n "appi-${WORKLOAD}-${ENVIRONMENT}" --resource-type Microsoft.Insights/components --query properties.ConnectionString)"
export NAMESPACE IMAGE_TAG ACR_LOGIN_SERVER SQL_SERVER SQL_DATABASE API_DB_USER API_CLIENT_ID MIGRATOR_CLIENT_ID KEY_VAULT_URI APPLICATIONINSIGHTS_CONNECTION_STRING

# Só estas variáveis são substituídas nos manifests.
VARS='${NAMESPACE} ${IMAGE_TAG} ${ACR_LOGIN_SERVER} ${SQL_SERVER} ${SQL_DATABASE} ${API_DB_USER} ${API_CLIENT_ID} ${MIGRATOR_CLIENT_ID} ${KEY_VAULT_URI} ${APPLICATIONINSIGHTS_CONNECTION_STRING}'
render() { envsubst "$VARS" < "$SCRIPT_DIR/k8s/$1"; }

log "Credenciais do cluster ${AKS_NAME}"
export KUBECONFIG="$(mktemp)"
trap 'rm -f "$KUBECONFIG"' EXIT
for attempt in 1 2 3 4 5; do
  az aks get-credentials -g "$RESOURCE_GROUP" -n "$AKS_NAME" --admin --file "$KUBECONFIG" --overwrite-existing --output none && break
  [ "$attempt" -eq 5 ] && { echo "##vso[task.logissue type=error]Não foi possível obter as credenciais do cluster."; exit 1; }
  sleep 5
done

log "Namespace e ServiceAccounts"
render 00-namespace.yaml | kubectl apply -f -
render 10-service-accounts.yaml | kubectl apply -f -

log "Migrations (imagem payments-migrations:${IMAGE_TAG})"
# Job é imutável: remove o do deploy anterior e cria o novo.
kubectl delete job payments-migrations -n "$NAMESPACE" --ignore-not-found --wait=true
render 20-migrations-job.yaml | kubectl apply -f -

for _ in $(seq 1 180); do
  succeeded="$(kubectl get job payments-migrations -n "$NAMESPACE" -o jsonpath='{.status.succeeded}')"
  failed="$(kubectl get job payments-migrations -n "$NAMESPACE" -o jsonpath='{.status.conditions[?(@.type=="Failed")].status}')"
  if [ "${succeeded:-0}" -ge 1 ]; then break; fi
  if [ "$failed" = "True" ]; then
    kubectl logs job/payments-migrations -n "$NAMESPACE" --all-containers --tail=200 || true
    echo "##vso[task.logissue type=error]Migrations falharam. A versão anterior da API continua no ar."
    exit 1
  fi
  sleep 5
done
if [ "${succeeded:-0}" -lt 1 ]; then
  kubectl logs job/payments-migrations -n "$NAMESPACE" --all-containers --tail=200 || true
  echo "##vso[task.logissue type=error]Migrations não terminaram a tempo."
  exit 1
fi
kubectl logs job/payments-migrations -n "$NAMESPACE" --all-containers --tail=50

log "API (imagem payments-api:${IMAGE_TAG})"
render 30-payments-api.yaml | kubectl apply -f -
if ! kubectl rollout status deployment/payments-api -n "$NAMESPACE" --timeout=300s; then
  kubectl get pods -n "$NAMESPACE" -l app.kubernetes.io/name=payments-api
  log "Rollout falhou: voltando para a versão anterior"
  kubectl rollout undo deployment/payments-api -n "$NAMESPACE"
  echo "##vso[task.logissue type=error]Nova versão não ficou pronta. Rollback aplicado."
  exit 1
fi

ip="$(kubectl get ingress payments-api -n "$NAMESPACE" -o jsonpath='{.status.loadBalancer.ingress[0].ip}')"
log "Deploy concluído: http://${ip:-<ip ainda sendo atribuído>}/health/ready"

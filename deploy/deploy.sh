#!/usr/bin/env bash
# Deploy da plataforma num ambiente: migrations primeiro (Payments, Sales e Analytics), depois as APIs.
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
SALES_DB_USER="id-${WORKLOAD}-${ENVIRONMENT}-sales"
ANALYTICS_DB_USER="id-${WORKLOAD}-${ENVIRONMENT}-analytics"
ACR_LOGIN_SERVER="$(az_value acr list -g "$SHARED_RESOURCE_GROUP" --query '[0].loginServer')"
SQL_SERVER="$(az_value sql server list -g "$RESOURCE_GROUP" --query '[0].fullyQualifiedDomainName')"
API_CLIENT_ID="$(az_value identity show -g "$RESOURCE_GROUP" -n "$API_DB_USER" --query clientId)"
SALES_CLIENT_ID="$(az_value identity show -g "$RESOURCE_GROUP" -n "$SALES_DB_USER" --query clientId)"
ANALYTICS_CLIENT_ID="$(az_value identity show -g "$RESOURCE_GROUP" -n "$ANALYTICS_DB_USER" --query clientId)"
MIGRATOR_CLIENT_ID="$(az_value identity show -g "$SHARED_RESOURCE_GROUP" -n "id-${WORKLOAD}-sql-migrator-${ENVIRONMENT}" --query clientId)"
KEY_VAULT_URI="$(az_value keyvault list -g "$RESOURCE_GROUP" --query "[0].properties.vaultUri")"
SERVICEBUS_NAME="$(az_value resource list -g "$RESOURCE_GROUP" --resource-type Microsoft.ServiceBus/namespaces --query '[0].name')"
SERVICEBUS_NAMESPACE="${SERVICEBUS_NAME}.servicebus.windows.net"
# Não é segredo: o Application Insights só aceita telemetria autenticada pelo Entra.
APPLICATIONINSIGHTS_CONNECTION_STRING="$(az_value resource show -g "$RESOURCE_GROUP" -n "appi-${WORKLOAD}-${ENVIRONMENT}" --resource-type Microsoft.Insights/components --query properties.ConnectionString)"
export NAMESPACE IMAGE_TAG ACR_LOGIN_SERVER SQL_SERVER SQL_DATABASE API_DB_USER API_CLIENT_ID SALES_DB_USER SALES_CLIENT_ID \
  ANALYTICS_DB_USER ANALYTICS_CLIENT_ID MIGRATOR_CLIENT_ID KEY_VAULT_URI SERVICEBUS_NAMESPACE APPLICATIONINSIGHTS_CONNECTION_STRING

# Só estas variáveis são substituídas nos manifests.
VARS='${NAMESPACE} ${IMAGE_TAG} ${ACR_LOGIN_SERVER} ${SQL_SERVER} ${SQL_DATABASE} ${API_DB_USER} ${API_CLIENT_ID} ${SALES_DB_USER} ${SALES_CLIENT_ID} ${ANALYTICS_DB_USER} ${ANALYTICS_CLIENT_ID} ${MIGRATOR_CLIENT_ID} ${KEY_VAULT_URI} ${SERVICEBUS_NAMESPACE} ${APPLICATIONINSIGHTS_CONNECTION_STRING}'
render() { envsubst "$VARS" < "$SCRIPT_DIR/k8s/$1"; }

# Roda um Job de migrations e espera. Falhou = para o deploy (a versão anterior continua no ar).
run_job() {
  local name="$1" manifest="$2" succeeded failed
  log "Migrations: ${name} (tag ${IMAGE_TAG})"
  # Job é imutável: remove o do deploy anterior e cria o novo.
  kubectl delete job "$name" -n "$NAMESPACE" --ignore-not-found --wait=true
  render "$manifest" | kubectl apply -f -

  for _ in $(seq 1 180); do
    succeeded="$(kubectl get job "$name" -n "$NAMESPACE" -o jsonpath='{.status.succeeded}')"
    failed="$(kubectl get job "$name" -n "$NAMESPACE" -o jsonpath='{.status.conditions[?(@.type=="Failed")].status}')"
    if [ "${succeeded:-0}" -ge 1 ]; then
      kubectl logs "job/$name" -n "$NAMESPACE" --all-containers --tail=50
      return 0
    fi
    if [ "$failed" = "True" ]; then break; fi
    sleep 5
  done

  kubectl logs "job/$name" -n "$NAMESPACE" --all-containers --tail=200 || true
  echo "##vso[task.logissue type=error]Migrations (${name}) falharam. A versão anterior das APIs continua no ar."
  exit 1
}

# Aplica uma API e espera ficar pronta; se não ficar, volta para a versão anterior.
deploy_api() {
  local name="$1" manifest="$2"
  log "API: ${name} (tag ${IMAGE_TAG})"
  render "$manifest" | kubectl apply -f -
  if ! kubectl rollout status "deployment/$name" -n "$NAMESPACE" --timeout=300s; then
    kubectl get pods -n "$NAMESPACE" -l "app.kubernetes.io/name=$name"
    log "Rollout de ${name} falhou: voltando para a versão anterior"
    kubectl rollout undo "deployment/$name" -n "$NAMESPACE" || true
    echo "##vso[task.logissue type=error]Nova versão de ${name} não ficou pronta. Rollback aplicado."
    exit 1
  fi
}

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

# Migrations das duas APIs antes de qualquer API nova subir.
run_job payments-migrations 20-migrations-job.yaml
run_job sales-migrations 40-sales-migrations-job.yaml
# Analytics por último: dá SELECT nas tabelas de origem, que já precisam existir.
run_job analytics-migrations 70-analytics-migrations-job.yaml

deploy_api payments-api 30-payments-api.yaml
deploy_api sales-api 50-sales-api.yaml
deploy_api analytics-api 80-analytics-api.yaml

log "Ingress"
# O ingress antigo (só da Payments) foi substituído pelo "platform" (/orders e /payments).
kubectl delete ingress payments-api -n "$NAMESPACE" --ignore-not-found
render 60-ingress.yaml | kubectl apply -f -

ip=""
for _ in $(seq 1 30); do
  ip="$(kubectl get ingress platform -n "$NAMESPACE" -o jsonpath='{.status.loadBalancer.ingress[0].ip}')"
  [ -n "$ip" ] && break
  sleep 5
done
log "Deploy concluído: http://${ip:-<ip ainda sendo atribuído>}  (POST /orders, POST /payments, GET /analytics/dashboard, GET /health/ready)"

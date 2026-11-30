#!/usr/bin/env bash
# Avalia um agente ANTES de ele ir para o ar.
#   ai/evaluate-agent.sh <pasta do agente> [ambiente] [--publish]
#
# 1. Publica a versão da branch como "<nome>-candidate" (o agente em uso não muda).
# 2. Cria um pedido de teste na lojinha, para os casos terem dados reais.
# 3. Roda eval/cases.json contra o candidato (regras + juiz de IA) e grava JUnit.
# 4. Com --publish e aprovado: publica a mesma definição com o nome oficial.
set -euo pipefail

AGENT_DIR="${1:?uso: evaluate-agent.sh <pasta do agente> [ambiente] [--publish]}"
ENVIRONMENT="${2:-dev}"
PUBLISH="${3:-}"
HERE="$(cd "$(dirname "$0")" && pwd)"
AGENT_DIR="$(cd "$AGENT_DIR" && pwd)"
source "$HERE/foundry-env.sh" "$ENVIRONMENT"

NAME="$(node -p 'require(process.argv[1]).name' "$AGENT_DIR/agent.json")"
# Juiz: modelo diferente do avaliado (definido em eval/cases.json), para não "corrigir a própria prova".
JUDGE_MODEL="$(node -p 'const s = require(process.argv[1]); s.judgeModel || require(process.argv[2]).model' "$AGENT_DIR/eval/cases.json" "$AGENT_DIR/agent.json")"

echo "==> candidato"
bash "$HERE/publish-agent.sh" "$AGENT_DIR" "$ENVIRONMENT" "$NAME-candidate"

echo "==> pedido de teste"
CUSTOMER_ID="$(node -p 'crypto.randomUUID()')"
ORDER="$(curl -sS --fail-with-body -m 60 --retry 3 -X POST "$STORE_API_URL/orders" \
  -H 'Content-Type: application/json' -H "Idempotency-Key: eval-$(node -p 'crypto.randomUUID()')" \
  -d "{\"customerId\":\"$CUSTOMER_ID\",\"currency\":\"BRL\",\"total\":39.8,\"items\":[{\"sku\":\"CAFE-01\",\"quantity\":2,\"unitPrice\":19.9}]}")" \
  || { echo "Não foi possível criar o pedido de teste: o ambiente $ENVIRONMENT está ligado?" >&2; exit 1; }
ORDER_ID="$(node -p 'JSON.parse(process.argv[1]).id' "$ORDER")"
# Espera o pagamento ser processado, para o status ser estável durante a avaliação.
for _ in $(seq 1 12); do
  curl -sS -m 20 "$STORE_API_URL/orders/$ORDER_ID" | grep -q '"PendingPayment"' || break
  sleep 5
done
echo "pedido $ORDER_ID"

echo "==> avaliação"
PROJECT_ENDPOINT="$PROJECT_ENDPOINT" FOUNDRY_TOKEN="$(foundry_token)" AGENT_NAME="$NAME-candidate" JUDGE_MODEL="$JUDGE_MODEL" \
CASES_FILE="$AGENT_DIR/eval/cases.json" JUNIT_FILE="${JUNIT_FILE:-}" \
ORDER_ID="$ORDER_ID" CUSTOMER_ID="$CUSTOMER_ID" MISSING_ID="$(node -p 'crypto.randomUUID()')" \
  node "$HERE/evaluate-agent.js"

if [ "$PUBLISH" = "--publish" ]; then
  echo "==> aprovado: publicando $NAME"
  bash "$HERE/publish-agent.sh" "$AGENT_DIR" "$ENVIRONMENT"
fi

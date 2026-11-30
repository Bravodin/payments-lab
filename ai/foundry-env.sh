# Descobre no Azure (em tempo de execução, nada versionado) o endpoint do projeto do Foundry e a URL do APIM.
#   source ai/foundry-env.sh <ambiente>
ENVIRONMENT="${1:-dev}"
AI_RG="rg-payments-ai-$ENVIRONMENT"
APP_RG="rg-payments-$ENVIRONMENT"

retry() { local out; for _ in 1 2 3 4 5; do out="$("$@" 2>/dev/null)" && [ -n "$out" ] && { echo "$out"; return 0; }; sleep 5; done; return 1; }

ACCOUNT="$(retry az cognitiveservices account list -g "$AI_RG" --query '[0].name' -o tsv)" \
  || { echo "Foundry não encontrado em $AI_RG" >&2; exit 1; }
PROJECT="$(retry az resource list -g "$AI_RG" --resource-type Microsoft.CognitiveServices/accounts/projects --query '[0].name' -o tsv)"
PROJECT="${PROJECT##*/}"
PROJECT_ENDPOINT="https://$ACCOUNT.services.ai.azure.com/api/projects/$PROJECT"
# Tools dos agentes: rota própria no API Management (modules/agent-gateway.bicep).
API_URL="$(retry az apim list -g "$APP_RG" --query '[0].gatewayUrl' -o tsv)/agents"
# API pública da lojinha (usada pela avaliação para criar um pedido de teste).
STORE_API_URL="${API_URL%/agents}/api"

foundry_token() { retry az account get-access-token --resource https://ai.azure.com --query accessToken -o tsv; }

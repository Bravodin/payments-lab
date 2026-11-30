#!/usr/bin/env bash
# Publica um agente da fábrica como uma NOVA VERSÃO no Microsoft Foundry.
#   ai/publish-agent.sh <pasta do agente> [ambiente] [nome]   ex.: ai/publish-agent.sh ai/agents/support dev
#   [nome] troca o nome publicado (ex.: payments-support-candidate, usado pela avaliação).
#
# Molde da fábrica: toda pasta de agente tem os mesmos arquivos
#   agent.json        nome, descrição e modelo
#   instructions.md   instruções (o "prompt" versionado no git)
#   openapi.json      tools: as APIs que o agente pode chamar (opcional; __API_URL__ é trocado pela URL do gateway dos agentes no APIM)
# Autenticação: só Microsoft Entra ID (o Foundry não aceita chave).
set -euo pipefail

AGENT_DIR="${1:?uso: publish-agent.sh <pasta do agente> [ambiente] [nome]}"
ENVIRONMENT="${2:-dev}"
HERE="$(cd "$(dirname "$0")" && pwd)"
source "$HERE/foundry-env.sh" "$ENVIRONMENT"

BODY="$(mktemp)"; trap 'rm -f "$BODY"' EXIT
node "$HERE/build-agent-body.js" "$AGENT_DIR" "$API_URL" "$BODY"
NAME="$(node -p 'require(process.argv[1]).name' "$(cd "$AGENT_DIR" && pwd)/agent.json")"
NAME="${3:-$NAME}"

RESPONSE="$(curl -sS --fail-with-body -m 120 -X POST "$PROJECT_ENDPOINT/agents/$NAME/versions?api-version=v1" \
  -H "Authorization: Bearer $(foundry_token)" -H 'Content-Type: application/json' --data-binary "@$BODY")"
echo "==> publicado: $(node -p 'JSON.parse(process.argv[1]).id' "$RESPONSE")"

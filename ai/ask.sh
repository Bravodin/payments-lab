#!/usr/bin/env bash
# Conversa com um agente publicado (última versão) e mostra os passos: tools chamadas e resposta.
#   ai/ask.sh <nome do agente> "<pergunta>" [ambiente]
set -euo pipefail
NAME="${1:?uso: ask.sh <nome do agente> \"<pergunta>\" [ambiente]}"
QUESTION="${2:?informe a pergunta}"
HERE="$(cd "$(dirname "$0")" && pwd)"
source "$HERE/foundry-env.sh" "${3:-dev}"

BODY="$(mktemp)"; OUT="$(mktemp)"; trap 'rm -f "$BODY" "$OUT"' EXIT
node -e 'require("fs").writeFileSync(process.argv[3], JSON.stringify({agent_reference: {type: "agent_reference", name: process.argv[1]}, input: process.argv[2]}))' \
  "$NAME" "$QUESTION" "$BODY"
curl -sS -m 180 -X POST "$PROJECT_ENDPOINT/openai/v1/responses" \
  -H "Authorization: Bearer $(foundry_token)" -H 'Content-Type: application/json' --data-binary "@$BODY" -o "$OUT"
node -e '
const r = JSON.parse(require("fs").readFileSync(process.argv[1], "utf8"));
if (r.error) { console.error("ERRO:", r.error.message); process.exit(1); }
for (const o of r.output ?? []) {
  if (o.type === "openapi_call") console.log("  [tool]", o.name);
  if (o.type === "message") console.log(o.content.map((c) => c.text).join(""));
}
const u = r.usage ?? {};
console.log(`  [tokens] entrada ${u.input_tokens ?? "?"}, saída ${u.output_tokens ?? "?"}`);' "$OUT"

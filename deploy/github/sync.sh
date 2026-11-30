#!/usr/bin/env bash
# Espelha a main do Azure DevOps no repositório público do GitHub.
#   deploy/github/sync.sh <diretório de um clone com o histórico completo da main>
# Variáveis: GITHUB_TOKEN (obrigatória para enviar), GITHUB_REPO (padrão Bravodin/payments-lab),
#            DRY_RUN=1 (só calcula o commit, não envia).
#
# Antes de publicar, remove de TODO o histórico arquivos que não devem ser públicos
# (um log de debug antigo com o ID da assinatura e um JSON gerado pelo Bicep).
# A limpeza é determinística: o mesmo histórico gera sempre os mesmos commits, então
# cada sincronização é só um "fast-forward" no GitHub. Se um dia não for, o push falha
# (sem --force), em vez de sobrescrever o que está publicado.
set -euo pipefail

SOURCE="${1:?uso: sync.sh <clone com histórico completo>}"
GITHUB_REPO="${GITHUB_REPO:-Bravodin/payments-lab}"
REMOVE_FROM_HISTORY="prod-whatif-debug.txt infrastructure/main.json"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

git clone --quiet --no-local --single-branch --branch main "$SOURCE" "$WORK/repo"
cd "$WORK/repo"

if [ "$(git rev-parse --is-shallow-repository)" = "true" ]; then
  echo "O clone de origem é raso (shallow): o histórico completo é necessário." >&2
  exit 1
fi

FILTER_BRANCH_SQUELCH_WARNING=1 git filter-branch --force --prune-empty \
  --index-filter "git rm -r --cached --ignore-unmatch --quiet $REMOVE_FROM_HISTORY" -- main >/dev/null

echo "==> main limpa: $(git log --oneline -1 main)"

# Garantia extra: nada removido pode sobrar no histórico publicado.
for path in $REMOVE_FROM_HISTORY; do
  if [ -n "$(git log main --format=%H -- "$path")" ]; then
    echo "ERRO: $path ainda aparece no histórico." >&2
    exit 1
  fi
done

if [ "${DRY_RUN:-0}" = "1" ]; then
  echo "DRY_RUN: nada enviado."
  exit 0
fi

: "${GITHUB_TOKEN:?defina GITHUB_TOKEN (token com permissão de escrita no repositório)}"
git push "https://x-access-token:${GITHUB_TOKEN}@github.com/${GITHUB_REPO}.git" main:main
echo "==> GitHub atualizado: https://github.com/${GITHUB_REPO}"

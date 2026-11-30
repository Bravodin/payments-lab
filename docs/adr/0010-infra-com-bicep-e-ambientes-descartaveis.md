# 0010. Infraestrutura com Bicep e ambientes descartáveis

- **Status:** Aceita
- **Data:** 2026-11-29
- **Work items:** AB#38, AB#44

## Contexto

Projeto de estudo com créditos limitados: os ambientes precisam subir e descer com
facilidade, sem configuração manual no portal.

## Decisão

- Tudo em **Bicep**, um `.bicepparam` por ambiente; recursos comuns em `shared.bicep`
  (ACR e identidades que sobrevivem ao destroy).
- Pipeline de infraestrutura manual com as ações `whatif`, `deploy` e `destroy`; o destroy
  também remove da lixeira os cofres do Key Vault do ambiente.
- Recursos baratos em dev (SQL serverless com pausa automática, AKS Free tier).

## Alternativas consideradas

- **Terraform:** igualmente válido; Bicep foi escolhido por ser nativo do Azure e sem estado
  para gerenciar.
- **Portal:** não reprodutível.

## Consequências

- Recriar um ambiente leva poucos minutos e é idêntico ao anterior.
- Pertencimento a grupos do Entra fica fora do Bicep (feito uma vez).

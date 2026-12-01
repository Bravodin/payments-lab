# 0015. Fábrica de agentes no Microsoft Foundry

- **Status:** Aceita
- **Data:** 2026-11-30
- **Work items:** 52 (Foundry no Bicep) e 57 (agente de suporte)

## Contexto

A plataforma ganha agentes de IA, começando por um de suporte ("cadê meu pedido?"). A meta
não é um protótipo isolado, e sim uma **fábrica**: cada agente novo deve sair com a mesma
disciplina das APIs (versionado no git, identidade própria, só o acesso necessário, testado,
observável), e o segundo agente deve sair bem mais rápido que o primeiro.

## Decisão

- **Microsoft Foundry** (recurso `AIServices` + projeto) em Brazil South, num resource group
  próprio (`rg-payments-ai-dev`), criado pelo Bicep (`deployAi`). **Sem chave**
  (`disableLocalAuth`): só Microsoft Entra ID, como SQL, Service Bus e App Insights.
- Modelos com cota já liberada (o `gpt-5.4-mini` tem cota zero): o agente usa **`gpt-4.1-mini`**,
  escolhido pela avaliação (ADR 0016); o `gpt-5-mini` é o juiz. Trocar é uma linha no `agent.json`.
- **Agente como código** (`ai/agents/<agente>/`): `agent.json` (nome, modelo),
  `instructions.md` (prompt versionado) e `openapi.json` (tools). Um único
  `ai/publish-agent.sh` publica qualquer agente como **nova versão** no Foundry Agent Service:
  esse é o molde da fábrica.
- As tools chamam um **gateway próprio dos agentes no API Management** (`/agents`,
  `modules/agent-gateway.bicep`), não a API da lojinha:
  - só `GET`: o agente de suporte **não consegue** criar nem alterar pedidos, mesmo que o
    modelo erre ou sofra injeção de prompt; a garantia está na infraestrutura, não no prompt;
  - **minimização de dados:** o `customerId` é removido da resposta antes de chegar ao modelo;
  - 404 vira `200 {"found": false}`: a tool OpenAPI do Foundry trata 4xx como falha e encerra
    a conversa; assim o agente responde "não encontrei" ao cliente.

## Consequências

- A API de pedidos segue REST correta (404 continua 404); o contrato para agentes evolui
  separado, e o API Management vira o ponto para limites de chamada e auditoria por agente.
- Instruções nunca usam dados reais como exemplo: no primeiro teste, o ID de um pedido real
  usado como exemplo foi repetido pelo agente a quem perguntou sem número.
- **Chat na lojinha (work item 54):** o API Management também é o gateway do chat
  (`/support/chat`): chama o agente com a **identidade gerenciada do APIM** (papel Foundry
  User), fixa o agente e limita a entrada. Escolhido no lugar de um serviço novo no AKS com
  Workload Identity: mesmo princípio (nenhuma chave), sem código nem deploy a mais.
  Limite conhecido: o APIM Consumption não tem limite de taxa por cliente; o teto de gasto é a
  cota do modelo (50 mil tokens por minuto).
- Pendentes: traces do agente no App Insights (55) e o segundo agente pelo mesmo molde (56).

# Fábrica de agentes

Agentes de IA do Payments Lab no **Microsoft Foundry**, produzidos com o mesmo molde.
Decisão e motivos: [ADR 0015](../docs/adr/0015-fabrica-de-agentes-no-foundry.md). Infraestrutura: `infrastructure/modules/foundry.bicep` e `agent-gateway.bicep`.

## O molde: um agente = uma pasta

```
ai/agents/<agente>/
  agent.json        nome, descrição, modelo e nome da tool
  instructions.md   instruções (o prompt, versionado e revisado em PR)
  openapi.json      tools: as rotas do gateway dos agentes que ele pode chamar
```

| Agente | O que faz | Tools |
|---|---|---|
| `payments-support` (`agents/support`) | "Cadê meu pedido?": status, total e itens | `getOrder` (somente leitura, sem dados do cliente) |

## Publicar e conversar

Pré-requisito: `az login` com uma conta do grupo de administradores do ambiente (papel **Foundry User**). Nada de chave: o Foundry só aceita Entra ID.

```bash
ai/publish-agent.sh ai/agents/support dev     # cria uma nova versão do agente
ai/ask.sh payments-support "Cadê meu pedido 00000000-0000-0000-0000-000000000000?"
```

O `ask.sh` mostra as tools que o agente chamou e os tokens gastos.

## Regras da fábrica

- **Segurança na infraestrutura, não no prompt:** o gateway (`/agents` no API Management) só expõe o que o agente pode fazer. O agente de suporte só tem `GET`.
- **Minimização:** o gateway remove dados que o agente não precisa (ex.: `customerId`).
- **Exemplos fictícios:** instruções nunca usam IDs reais.
- **Toda mudança de agente é um PR**, como código.

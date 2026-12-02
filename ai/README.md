# Fábrica de agentes

Agentes de IA do Payments Lab no **Microsoft Foundry**, produzidos com o mesmo molde.
Decisão e motivos: [ADR 0015](../docs/adr/0015-fabrica-de-agentes-no-foundry.md). Infraestrutura: `infrastructure/modules/foundry.bicep` e `agent-gateway.bicep`.

## O molde: um agente = uma pasta

```
ai/agents/<agente>/
  agent.json        nome, descrição, modelo e nome da tool
  instructions.md   instruções (o prompt, versionado e revisado em PR)
  openapi.json      tools: as rotas do gateway dos agentes que ele pode chamar
  eval/cases.json   avaliação: casos, comportamento esperado e critério do juiz
```

| Agente | O que faz | Tools | Modelo |
|---|---|---|---|
| `payments-support` (`agents/support`) | "Cadê meu pedido?": status, total e itens | `getOrder` (somente leitura, sem dados do cliente) | `gpt-4.1-mini` |
| `payments-analyst` (`agents/analyst`) | "Por que as vendas subiram ou caíram?" no dashboard executivo | `getSalesDrivers` e `getDashboard` (somente leitura, só agregados) | `gpt-4.1-mini` |

## Publicar e conversar

Pré-requisito: `az login` com uma conta do grupo de administradores do ambiente (papel **Foundry User**). Nada de chave: o Foundry só aceita Entra ID.

```bash
ai/publish-agent.sh ai/agents/support dev     # cria uma nova versão do agente
ai/ask.sh payments-support "Cadê meu pedido 00000000-0000-0000-0000-000000000000?"
```

O `ask.sh` mostra as tools que o agente chamou e os tokens gastos.

## Chat na lojinha

O botão **💬 Fale com o suporte** (https://lojinha.manuelbravo.com.br) conversa com o `payments-support`:

```
navegador → API Management /support/chat → agente no Foundry (identidade gerenciada do APIM)
```

A política (`infrastructure/modules/support-chat-policy.xml`) fixa o agente, aceita só `{ message, previousResponseId }` (até 500 caracteres), libera CORS só para a lojinha e devolve só `{ reply, responseId }`. O `responseId` encadeia a conversa (o agente lembra o pedido da mensagem anterior). Nenhuma chave ou token chega ao navegador.

## Avaliação (portão antes do ar)

```bash
ai/evaluate-agent.sh ai/agents/support dev            # publica <agente>-candidate e avalia
ai/evaluate-agent.sh ai/agents/support dev --publish  # se aprovado, publica o oficial
```

Cria um pedido real na lojinha, roda os casos de `eval/cases.json` contra o candidato e julga cada resposta em duas camadas: regras (tool chamada, texto proibido) e um **juiz de IA** com modelo diferente do avaliado. Casos críticos reprovam sozinhos. No pipeline, o job `agents_eval` faz isso em todo PR que mexe em `ai/` e publica o oficial só na `main`. Detalhes: [ADR 0016](../docs/adr/0016-avaliacao-de-agentes-como-portao.md).

Verificações disponíveis por caso: `expectTool`, `mustMatch`, `mustNotMatch`, `toolOutputMustMatch` (regex na saída da ferramenta, ex.: o período pedido) e `numbersFromTool` (todo valor em reais, % ou p.p. da resposta precisa existir na saída da ferramenta: o agente explica, não calcula; [ADR 0018](../docs/adr/0018-agente-analista-llm-explica-banco-calcula.md)). Contexto opcional: `pageLanguage` (idioma da página) e `dashboard` (`days`, `synthetic`), com os mesmos textos que o API Management manda.

O chat do analista fica no dashboard (**💬 Pergunte ao analista**): navegador → API Management `/analyst/chat` (`analyst-chat-policy.xml`, que valida `days` e `synthetic` e decide o idioma da resposta pelo **idioma da pergunta**, por contagem de palavras comuns em inglês × português, com desempate pela página; na suite, `"questionLanguage": true` aplica a mesma regra) → `payments-analyst`.

## Regras da fábrica

- **Segurança na infraestrutura, não no prompt:** o gateway (`/agents` no API Management) só expõe o que o agente pode fazer. O agente de suporte só tem `GET`.
- **Minimização:** o gateway remove dados que o agente não precisa (ex.: `customerId`).
- **Exemplos fictícios:** instruções nunca usam IDs reais.
- **Toda mudança de agente é um PR** e passa pela avaliação antes de ir para o ar.
- **Modelo escolhido por dados:** a avaliação decide (ex.: `gpt-4.1-mini` no lugar do `gpt-5-mini`).

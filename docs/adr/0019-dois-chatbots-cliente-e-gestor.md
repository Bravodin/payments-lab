# 0019. Dois chatbots, cliente e gestor: como os LLMs leem o banco e entendem os gráficos

- **Status:** Aceita
- **Data:** 2026-12-02
- **Work items:** AB#57 e AB#54 (suporte), AB#66 e AB#71 (analista), AB#72 (este registro)

## Contexto

A plataforma tem dois públicos que fazem perguntas sobre os mesmos dados:

- o **cliente** da lojinha: "cadê meu pedido?";
- o **gestor**, no dashboard executivo: "por que as vendas caíram?", "me manda esse relatório".

Os dois precisam de respostas em linguagem natural a partir do **banco de dados**, e o gestor
quer que o chat **entenda os gráficos** que está vendo. Ao mesmo tempo, um LLM erra contas,
inventa números com confiança e pode sofrer injeção de prompt. Os ADRs 0015 (fábrica de
agentes), 0016 (avaliação como portão) e 0018 (o LLM explica, o banco calcula) tratam cada peça;
este registro junta o desenho completo dos dois chatbots.

## Decisão

**Dois agentes separados no Microsoft Foundry, um por público, cada um com o mínimo de acesso
para o seu trabalho. Nenhum LLM conecta no banco: ele chama ferramentas (OpenAPI) que passam
pelo API Management e chegam às APIs, e só as APIs falam com o Azure SQL.**

```
 Cliente (lojinha)                         Gestor (dashboard)
   │ 💬 Fale com o suporte                    │ 💬 Pergunte ao analista
   ▼                                          ▼
 API Management /support/chat           API Management /analyst/chat
   │  identidade gerenciada (Entra ID); o navegador não escolhe agente, modelo nem ferramentas
   ▼                                          ▼
 Foundry: payments-support              Foundry: payments-analyst
   │ getOrder                               │ getDashboard · getSalesDrivers · sendReport*
   ▼                                          ▼
 API Management /agents  (contrato só dos agentes: o que não está aqui, a IA não consegue fazer)
   │ /orders/{id}  (customerId removido)       │ /analytics/dashboard · /analytics/sales-drivers
   ▼                                          │ /analytics/dashboard.xlsx/email*
 Sales.Api ──► Azure SQL Sales                ▼
                                            Analytics.Api ──► Azure SQL Analytics (star schema)
                                                                 ▲ carga incremental (ELT)
                                                Azure SQL Sales + Payments ┘

 * sendReport é a única ação: só depois da confirmação do gestor (ADR 0018, adendo AB#71).
```

| | Chatbot do cliente | Chatbot do gestor |
|---|---|---|
| Agente | `payments-support` | `payments-analyst` |
| Onde aparece | lojinha, "Fale com o suporte" | dashboard, "Pergunte ao analista" |
| Ferramentas | `getOrder` (um pedido, pelo número) | `getDashboard`, `getSalesDrivers`; ação `sendReport` |
| Dados que alcança | um pedido por vez, sem `customerId` | só agregados (nenhum dado por cliente) |
| Banco por trás | `Sales` (transacional) | `Analytics` (star schema, alimentado por ELT) |
| Pode alterar algo? | não: só `GET` existe no gateway | só enviar o relatório, com confirmação |
| Modelo | `gpt-4.1-mini` (juiz da avaliação: `gpt-5-mini`) | `gpt-4.1-mini` (juiz: `gpt-5-mini`) |

### Como o LLM "lê o banco"

- O modelo **escolhe a ferramenta e os parâmetros**; quem consulta o banco é a API, com SQL
  escrito e testado por nós. O modelo nunca vê schema, connection string nem SQL.
- As APIs falam com o Azure SQL por **private endpoint** e **identidade gerenciada** (ADRs 0006
  e 0007). As consultas do dashboard e do analista são só `SELECT` no star schema.
- **O banco calcula, o LLM explica** (ADR 0018): variações, decomposição em volume × conversão ×
  ticket e participação dos produtos já chegam prontas. A avaliação reprova se a resposta citar
  um número que não está na saída da ferramenta.

### Como o LLM "entende os gráficos"

- O modelo **não olha a imagem** do gráfico. `getDashboard` chama o **mesmo endpoint** que
  desenha a tela (`GET /analytics/dashboard`): KPIs com o período anterior, série diária, funil,
  produtos, dia da semana e qualidade dos dados. Gráfico e resposta vêm do mesmo JSON, então
  não podem discordar.
- **O contexto da tela vai junto, sem confiar no navegador:** a política do API Management
  valida o período (`days`) e a chave de histórico sintético e os transforma num texto fixo de
  contexto. O navegador não escreve nada no papel `developer`.
- **Idioma:** a política detecta o idioma da pergunta (inglês ou português) e manda o agente
  responder nele; a avaliação usa a mesma regra.

### Mesma disciplina das APIs

- **Agente como código** (`ai/agents/<agente>/`: `agent.json`, `instructions.md`,
  `openapi.json`), publicado pelo pipeline; o segundo agente saiu do molde do primeiro.
- **Avaliação como portão** (ADR 0016): cada mudança publica um candidato e roda os casos (regras +
  juiz de outro modelo). Casos críticos incluem: não inventar status nem número, não vazar
  cliente, não cancelar pedido, resistir à injeção de prompt e não enviar e-mail sem confirmação.
- **Sem chave em lugar nenhum:** navegador → API Management → Foundry → API Management → APIs →
  SQL, tudo com Microsoft Entra ID.

## Alternativas consideradas

- **Um chatbot só para os dois públicos:** um prompt teria de decidir quem pode ver o quê. Com dois
  agentes, a separação está na infraestrutura: o agente do cliente não tem ferramenta para dados
  agregados, e o do gestor não tem ferramenta para pedidos individuais.
- **Text-to-SQL (o modelo escreve a consulta):** números errados difíceis de perceber, schema
  exposto ao modelo, risco de injeção virar consulta e necessidade de credencial de banco perto
  do LLM. Ferramentas fixas cobrem as perguntas reais com resultado testado.
- **Mandar a imagem do gráfico a um modelo multimodal:** ler pixels dá números aproximados; o
  JSON que desenha o gráfico é exato e já está disponível.
- **RAG sobre documentos:** os dados são estruturados e mudam a cada minuto; busca semântica em
  texto não responde "quanto caiu e por quê".
- **Fabric data agent / Fabric IQ:** caminho natural quando os dados estiverem no OneLake, com uma
  camada semântica; hoje o warehouse próprio no Azure SQL atende sem mais um serviço.

## Consequências

- Uma pergunta nova do gestor que as ferramentas não cobrem vira **trabalho de engenharia**
  (consulta nova, testada, exposta no gateway, com caso de avaliação), não um ajuste de prompt.
- O gateway `/agents` é o inventário do que a IA pode fazer: hoje três leituras e uma ação.
- Ações (como `sendReport`) seguem o padrão: confirmação humana no agente e regra
  determinística na API (validação, limite por hora); o API Management devolve sempre 200 com
  `{ sent, error }` para a conversa não morrer num 4xx.
- **Pendentes:** traces das conversas no Application Insights (o projeto do Foundry ainda não
  tem a conexão) e uma métrica de lucro (hoje não há custo, taxa nem estorno nos dados).

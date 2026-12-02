# Payments Lab

Plataforma de pagamentos de estudo, com duas APIs .NET 10 (**Sales** e **Payments**) rodando
no **AKS**, 100% Azure: Azure Repos, Azure Pipelines, Bicep, Azure SQL, Key Vault, Service Bus
e Container Registry.

O foco são os problemas reais de pagamento, cada um com teste automatizado:

- **nunca cobrar duas vezes** (idempotência, concorrência entre pods, mensagens repetidas);
- **nunca perder um pagamento** (timeout no provedor, pod que cai no meio, reconciliação);
- **nunca ficar inconsistente** entre banco e mensageria (outbox transacional);
- **nenhum segredo** no código, no repositório, no pipeline ou no cluster.

## Arquitetura

### No Azure (ambiente dev)

```
                                 Internet
                                 │ HTTP
┌────────────────────────────────┼──────────────────────────────────────────┐
│ rg-payments-dev                │                                          │
│  ┌─────────────────────────────┼─────────────────────────────────────┐    │
│  │ VNet 10.10.0.0/16           ▼                                     │    │
│  │  ┌─ snet-aks ──────────────────────────────────────────────────┐  │    │
│  │  │ AKS (2 nós)   Ingress NGINX (add-on App Routing)            │  │    │
│  │  │                          │                                  │  │    │
│  │  │        payments-api (2 réplicas)   Job payments-migrations  │  │    │
│  │  │           │      │                       │                  │  │    │
│  │  └───────────┼──────┼───────────────────────┼──────────────────┘  │    │
│  │              │      │                       │ Workload Identity   │    │
│  │  ┌───────────┼──────┼───────────────────────┼ private endpoints┐  │    │
│  │  │           ▼      ▼                       ▼                  │  │    │
│  │  │      Key Vault Azure SQL (Payments) ◄────┘                  │  │    │
│  │  │   (só leitura)   (acesso público desligado)                 │  │    │
│  │  └─────────────────────────────────────────────────────────────┘  │    │
│  └───────────────────────────────────────────────────────────────────┘    │
└───────────────────────────────────────────────────────────────────────────┘
┌─ rg-payments-shared ──────────────────────────────────────────────────────┐
│ Azure Container Registry (imagens por commit)                             │
│ Identidades dos Jobs de migrations (membros do grupo admin do SQL)        │
└───────────────────────────────────────────────────────────────────────────┘
```

- SQL e Key Vault **só aceitam conexões de dentro da VNet** (private endpoints). Nem o
  administrador consegue acessá-los pela internet.
- Cada carga tem a **própria identidade**: a API só lê e escreve dados e só lê segredos; o Job
  de migrations é o único que altera o schema.
- qa e prod seguem o mesmo desenho (VNets 10.20 e 10.30), criados sob demanda.
- A Sales.Api roda no mesmo cluster (banco `Sales` próprio no mesmo Azure SQL) e as APIs
  conversam pelo **Azure Service Bus** (filas `payment-requests` e `payment-results`), com
  acesso só por identidade do Entra e papéis por fila.
- Um IP público (ingress) para as APIs: `/orders` → Sales, `/payments` → Payments,
  `/analytics` → Analytics.
- A **Analytics.Api** tem o próprio banco (`Analytics`, um **star schema**) e o alimenta com uma
  **carga incremental** a cada 60 s, lendo Sales e Payments com uma identidade que só tem
  `SELECT` nas tabelas de origem. Ela serve o **dashboard executivo** da lojinha
  ([ADR 0017](docs/adr/0017-analytics-star-schema-e-carga-incremental.md)), também em
  **Excel** (`GET /analytics/dashboard.xlsx`), com os mesmos números da tela.

### Fluxo de um pedido (mensageria)

Nenhuma chamada HTTP entre as APIs: a Sales e a Payments só conversam por filas.

```
 Cliente          Sales.Api                Service Bus              Payments.Api      Provedor
    │ POST /orders    │                         │                         │               │
    │────────────────►│ pedido + mensagem       │                         │               │
    │                 │ (mesma transação)       │                         │               │
    │◄── 201 ─────────│                         │                         │               │
    │ PendingPayment  │ outbox ── publica ─────►│ payment-requests        │               │
    │                 │                         │────────── consome ─────►│ cobra ───────►│
    │                 │                         │                         │◄─ Paid ───────│
    │                 │                         │                         │ pagamento +   │
    │                 │                         │                         │ mensagem      │
    │                 │                         │ payment-results ◄── outbox (mesma trans.)│
    │                 │◄────────── consome ─────│                         │               │
    │                 │ pedido Paid             │                         │               │
    │ GET /orders/{id}│                         │                         │               │
    │◄── Paid ────────│                         │                         │               │
```

### Estados

```
Pagamento:  Pending ─► Processing ─► Paid
                           │     └─► Failed
                           ▼
                        Unknown ──(reconciliação)──► Paid / Failed

Pedido:     PendingPayment ─► Paid
                   │     └──► PaymentFailed
                   └────────► Cancelled (só antes do pagamento)
```

`Unknown` é o estado que evita a cobrança dupla: quando o provedor não responde (timeout), não
se sabe se cobrou. O pagamento fica `Unknown` e a **reconciliação** consulta o provedor depois.

### Agentes de IA: dois chatbots, um para o cliente e um para o gestor

Dois agentes no **Microsoft Foundry**, cada um com o mínimo de acesso para o seu público.
**Nenhum LLM conecta no banco:** o agente chama ferramentas (OpenAPI) que passam pelo
API Management e chegam às APIs, e só as APIs consultam o Azure SQL
([ADR 0019](docs/adr/0019-dois-chatbots-cliente-e-gestor.md)).

```
 Cliente (lojinha)                         Gestor (dashboard)
   │ 💬 Fale com o suporte                    │ 💬 Pergunte ao analista
   ▼                                          ▼
 API Management /support/chat           API Management /analyst/chat
   │  identidade gerenciada (Entra ID): nenhuma chave no navegador
   ▼                                          ▼
 Foundry: payments-support              Foundry: payments-analyst
   │ getOrder                               │ getDashboard · getSalesDrivers · sendReport*
   ▼                                          ▼
 API Management /agents  (o contrato dos agentes: o que não está aqui, a IA não consegue fazer)
   ▼                                          ▼
 Sales.Api ──► Azure SQL Sales            Analytics.Api ──► Azure SQL Analytics (star schema)

 * única ação: enviar o relatório por e-mail, só depois da confirmação do gestor
```

| | Cliente | Gestor |
|---|---|---|
| Agente | `payments-support` | `payments-analyst` |
| Pergunta típica | "cadê meu pedido?" | "por que as vendas caíram?", "me manda o relatório" |
| Ferramentas | `getOrder` (um pedido, sem `customerId`) | `getDashboard`, `getSalesDrivers`, `sendReport` (com confirmação) |
| Dados | um pedido por vez | só agregados, nenhum dado por cliente |

- **Ler o banco:** o modelo escolhe a ferramenta e os parâmetros; o SQL é escrito e testado por
  nós. **O banco calcula, o LLM explica** ([ADR 0018](docs/adr/0018-agente-analista-llm-explica-banco-calcula.md)):
  a avaliação reprova se a resposta citar um número que não veio da ferramenta.
- **Entender os gráficos:** o analista não olha a imagem. `getDashboard` é o **mesmo endpoint
  que desenha a tela**, então gráfico e resposta vêm do mesmo JSON. O período e a chave de
  histórico sintético da tela chegam ao agente pela política do API Management (validados ali;
  o navegador não escreve instruções para o modelo). A resposta sai no idioma da pergunta.
- **Agente como código e avaliação como portão** ([ADR 0015](docs/adr/0015-fabrica-de-agentes-no-foundry.md),
  [ADR 0016](docs/adr/0016-avaliacao-de-agentes-como-portao.md)): `ai/agents/<agente>/`
  (`agent.json`, `instructions.md`, `openapi.json`); o pipeline publica um candidato, roda os
  casos (regras + juiz `gpt-5-mini`) e só então publica o oficial.
- O dashboard tem o botão **🧭 Arquitetura** com este desenho, incluindo Excel Online
  (SharePoint) e e-mail (Communication Services), que são código determinístico, sem IA.

### Decisões de desenho

| Problema | Solução |
|---|---|
| Duas requisições (ou pods) com a mesma `Idempotency-Key` | **índice único** no banco: o `INSERT` decide quem chegou primeiro; o perdedor devolve o pagamento existente |
| Mesma chave com outro valor | `422`, nunca cobra |
| Timeout ou erro no provedor | `Unknown` + **reconciliação** periódica; `NotFound` no provedor só vira `Failed` após 24 h |
| Duas atualizações concorrentes do mesmo registro | **concorrência otimista** (`rowversion`): a segunda falha em vez de sobrescrever |
| Gravar no banco e publicar mensagem não é atômico | **outbox transacional** nas duas APIs, publicador com reserva de lote (`UPDLOCK, READPAST`) |
| Mensagem entregue mais de uma vez | consumidores **idempotentes** (chave `order-<id>`, estado atual do pedido) |
| Mensagem que nunca vai funcionar | **dead-letter** imediata, sem travar a fila; erro passageiro volta para nova tentativa |
| Total do pedido divergente da soma dos itens | `422`: não cobra um valor que o cliente não viu |
| Segredos | **Workload Identity** (Entra) para SQL e Key Vault; local: `user-secrets` e `.env` |
| Schema do banco | migrations por **Job no cluster**, antes da API; se falhar, a versão anterior continua no ar |
| Deploy | rolling update sem indisponibilidade; rollback automático se a nova versão não ficar pronta |
| Organização do código | **vertical slices** (um projeto por API, pasta por funcionalidade); **um banco por serviço** |

### Decisões registradas (ADR)

Cada decisão tem um ADR com contexto, alternativas consideradas e consequências, em
[`docs/adr`](docs/adr/README.md):

| ADR | Decisão |
|---|---|
| [0001](docs/adr/0001-vertical-slices-e-um-projeto-por-api.md) | Vertical slices e um projeto por API |
| [0002](docs/adr/0002-idempotencia-por-indice-unico.md) | Idempotência garantida por índice único no banco |
| [0003](docs/adr/0003-estado-unknown-e-reconciliacao.md) | Estado Unknown e reconciliação com o provedor |
| [0004](docs/adr/0004-outbox-transacional.md) | Outbox transacional para publicar mensagens |
| [0005](docs/adr/0005-consumidores-idempotentes-e-dead-letter.md) | Consumidores idempotentes e dead-letter |
| [0006](docs/adr/0006-sem-segredos-workload-identity.md) | Sem segredos: Workload Identity e Microsoft Entra |
| [0007](docs/adr/0007-dados-so-pela-rede-privada.md) | Dados só pela rede privada |
| [0008](docs/adr/0008-migrations-por-job-no-cluster.md) | Migrations por Job no cluster, antes da API |
| [0009](docs/adr/0009-um-banco-por-servico.md) | Um banco por serviço |
| [0010](docs/adr/0010-infra-com-bicep-e-ambientes-descartaveis.md) | Infraestrutura com Bicep e ambientes descartáveis |
| [0011](docs/adr/0011-testes-com-dependencias-reais.md) | Testes com dependências reais (Testcontainers) |
| [0012](docs/adr/0012-observabilidade-com-opentelemetry.md) | Observabilidade com OpenTelemetry e Application Insights |
| [0013](docs/adr/0013-service-bus-basic-com-acesso-so-por-identidade.md) | Service Bus Basic com acesso só por identidade |
| [0014](docs/adr/0014-lojinha-estatica-com-api-management.md) | Lojinha estática no Static Web Apps, atrás do API Management |
| [0015](docs/adr/0015-fabrica-de-agentes-no-foundry.md) | Fábrica de agentes no Microsoft Foundry |
| [0016](docs/adr/0016-avaliacao-de-agentes-como-portao.md) | Avaliação automática como portão dos agentes |
| [0017](docs/adr/0017-analytics-star-schema-e-carga-incremental.md) | Analytics: star schema próprio, alimentado por carga incremental (ELT) |
| [0018](docs/adr/0018-agente-analista-llm-explica-banco-calcula.md) | Agente analista: o LLM explica, o banco calcula |
| [0019](docs/adr/0019-dois-chatbots-cliente-e-gestor.md) | Dois chatbots, cliente e gestor: como os LLMs leem o banco e entendem os gráficos |

## Estrutura do repositório

```
├── src/
│   ├── Payments.Api/
│   │   ├── Features/Payments/        POST/GET /payments, handler, provedor, estados
│   │   │   ├── Persistence/          EF Core, SQL stores, migrations
│   │   │   └── Reconciliation/       reconciliação de pagamentos Unknown
│   │   ├── Messaging/                outbox, publicador, consumidor do Service Bus
│   │   ├── Health/                   /health/live e /health/ready
│   │   ├── Telemetry.cs              OpenTelemetry: traces e métricas de negócio
│   │   ├── Dockerfile                imagem da API
│   │   └── Dockerfile.migrations     imagem do Job (migration bundle + sqlcmd)
│   └── Sales.Api/
│       └── Features/Orders/          POST/GET /orders, outbox, consumidor de resultados
├── tests/
│   ├── Payments.Tests/               unidade, HTTP, SQL e Service Bus reais (Testcontainers)
│   └── Sales.Tests/
├── docs/adr/                         decisões de arquitetura (ADR)
├── docs/analytics/metricas.md        definição de cada métrica do dashboard executivo
├── infrastructure/                   Bicep (rede, SQL, Key Vault, AKS, ACR) e pipeline de infra
├── docs/postman/                     collection do Postman/Insomnia com todas as operações
├── storefront/                       lojinha (HTML + JavaScript) publicada no Static Web Apps
├── deploy/
│   ├── k8s/                          manifests do Kubernetes
│   ├── migrations/                   script do Job de migrations
│   ├── servicebus-emulator/          filas do emulador local
│   └── deploy.sh                     deploy de um ambiente (migrations + API)
├── azure-pipelines.yml               CI/CD: testes, imagens, deploy dev → qa → prod
└── docker-compose.yml                SQL Server + emulador do Service Bus locais
```

## O que já foi feito

| Work item | Entrega |
|---|---|
| 37 | Scaffold da solução (.NET 10, duas APIs, testes) |
| 38 | Estrutura do Bicep por ambiente |
| 39 | `POST /payments` idempotente (estados, `Idempotency-Key`, `422`, concorrência) |
| 40 | Limpeza de arquivos gerados e de debug |
| 41 | Reconciliação de pagamentos `Unknown` com o provedor |
| 42 | Persistência em SQL Server com EF Core (índice único, `rowversion`, Testcontainers) |
| 43 | Pipeline de CI no Azure Pipelines |
| 44 | Azure SQL e rede no Bicep (private endpoint, só Entra ID) |
| 45 | Containers das APIs, health checks e Azure Container Registry |
| 46 | AKS, Workload Identity, Job de migrations e deploy contínuo |
| 47 | Key Vault para segredos externos |
| 48 | Sales.Api: criar e consultar pedidos |
| 49 | Outbox transacional: a Sales pede o pagamento pelo Service Bus |
| 50 | Payments consome o pedido de pagamento e devolve o resultado |
| 51 | Observabilidade: OpenTelemetry, Application Insights, trace de ponta a ponta, painel e alerta |
| 52 | Service Bus no Azure e Sales.Api no AKS (tudo na nuvem) |
| 53 | Lojinha (Static Web Apps) e API Management (HTTPS e CORS) |
| 63 | Analytics: star schema, carga incremental e dashboard executivo na lojinha |
| 64 | Exportar o dashboard executivo para Excel |
| 66 | Agente analista: por que as vendas subiram ou caíram (o LLM explica, o banco calcula) |
| 67 | Excel com aba de dados e tabelas dinâmicas |
| 68 | Abrir o Excel no Excel Online (SharePoint, link por 24 h) |
| 69 | Enviar o Excel por e-mail (Azure Communication Services) |
| 70 | Diagrama de agentes, dados e integrações dentro do dashboard |
| 71 | Agente analista: ferramenta `sendReport`, com confirmação do gestor |
| 72 | ADR 0019 e README: arquitetura dos dois chatbots |

**Próximos:** um
repositório separado com uma lojinha e um simulador de caos que tenta quebrar essas garantias.

## Testes

**170 testes automatizados**, todos rodando no CI a cada PR e a cada merge na `main`
(2 a 3 minutos, porque sobem SQL Server e Service Bus reais).

| Tipo | Payments | Sales | Analytics | Total | O que prova |
|---|---|---|---|---|---|
| **Unidade** | 37 | 20 | 39 | **96** | estados e transições, validações, reconciliação (relógio controlado), regras dos consumidores das filas, outbox (falha do broker, reenvio, espera crescente), continuidade do trace, o histórico sintético (determinístico e coerente) , a planilha do dashboard (abas, números, formatos, PT/EN, aba Dados e tabelas dinâmicas), a publicação no SharePoint (Graph falso: upload, link anônimo com validade, erro sem vazar o corpo), o envio por e-mail (validação do endereço, anexo, PT/EN) e a decomposição do TPV (volume, conversão, ticket somam a variação) |
| **HTTP** (API em memória) | 15 | 20 | 2 | **37** | idempotência (`201` × `200`), `422` e `400`, 20 requisições simultâneas com a mesma chave, health checks, chave do Key Vault, pedido gravando a mensagem no outbox, JSON do dashboard e o Excel com os mesmos números do JSON |
| **Integração** (Testcontainers) | 13 | 11 | 13 | **37** | o que só um banco e um broker de verdade garantem (detalhes abaixo) |
| **Total** | **65** | **51** | **54** | **170** | |

Os testes do Analytics sobem um SQL Server com as **migrations reais de Sales e Payments**
(as fontes) e provam a carga incremental (lotes, só o que mudou, rodar de novo não duplica,
`Unknown` resolvido continua marcado, uma carga por vez) e cada métrica do dashboard sobre
dados conhecidos, inclusive as checagens de qualidade.

Os testes de integração rodam contra **SQL Server** e o **emulador do Service Bus** reais,
com as migrations do projeto aplicadas ([ADR 0011](docs/adr/0011-testes-com-dependencias-reais.md)):

- **índice único:** 10 inserções simultâneas com a mesma chave geram um único registro;
- **dois "pods":** duas instâncias da API no mesmo banco, 20 requisições, uma única cobrança;
- **concorrência otimista (`rowversion`):** duas atualizações do mesmo registro, a segunda falha
  em vez de sobrescrever;
- **outbox:** estado e mensagem gravados juntos ou nenhum dos dois; publicadores simultâneos
  (`UPDLOCK, READPAST`) nunca pegam a mesma mensagem;
- **Service Bus:** o pedido chega à fila; a mesma mensagem entregue duas vezes é cobrada uma vez;
  mensagem malformada vai para a dead-letter sem travar a fila; o resultado volta e marca o
  pedido como `Paid`.

A lojinha (HTML e JavaScript) não tem testes automatizados; é validada manualmente no navegador.

```powershell
dotnet test PaymentsPlatform.slnx                                       # tudo (Docker rodando)
dotnet test PaymentsPlatform.slnx --filter "FullyQualifiedName!~.Sql.&FullyQualifiedName!~.ServiceBus."   # só os rápidos, sem Docker
```

## Lojinha (demonstração)

**https://lojinha.manuelbravo.com.br**

Site estático em HTML e JavaScript (`storefront/`), publicado no **Azure Static Web Apps**
(Free, sem VM). É um **cliente externo**: só conhece o contrato HTTP das APIs, sem nenhuma
referência ao código delas. Decisão registrada no [ADR 0014](docs/adr/0014-lojinha-estatica-com-api-management.md).

### O que ela faz

| Recurso | O que mostra |
|---|---|
| Vitrine, carrinho e **Comprar** | o pedido nasce `PendingPayment` e passa a `Paid` ao vivo (Sales → Service Bus → Payments → Sales) |
| **Duplo clique** | 5 envios simultâneos com a **mesma** `Idempotency-Key` → 1 pedido (as outras respostas devolvem o mesmo) |
| **Sem idempotência** | 5 envios com chaves **diferentes** → 5 pedidos: o cliente seria cobrado 5 vezes |
| Painel **Chamadas HTTP** | cada chamada (hora, rota, status, ms); clique para ver Idempotency-Key, pedido, request e response. Botões *Expandir/Colapsar tudo* e *Limpar* |
| **Arquitetura** | as camadas que uma compra atravessa: navegador → Cloudflare → Static Web Apps → API Management → AKS → Service Bus → SQL |
| Ambiente desligado | sem resposta da API em 8 s, mostra "Ambiente da lojinha de pagamentos desligado" |

### Como ela se conecta

```
navegador ─► Cloudflare (DNS) ─► Static Web Apps (página)
navegador ─► API Management (HTTPS + CORS) ─► ingress do AKS ─► Sales / Payments
```

A página em https não pode chamar uma API em http (o navegador bloqueia), por isso as
chamadas passam pelo **API Management**, que dá HTTPS e libera o CORS só para a lojinha.

### Como publicar

Pré-requisitos: `az` logado e Node.js (para o `npx`).

```bash
deploy/storefront/publish.sh dev
```

O script lê do Azure, na hora, o endereço da API e o token de deploy (nada fica guardado),
gera o `config.js` só na cópia publicada e publica no Static Web App. Não há etapa de build:
para mudar a lojinha, edite `storefront/` e publique de novo.

Para testar, abra o endereço com o ambiente ligado. Com o cluster desligado, a lojinha mostra
a página de ambiente desligado (o resto continua no ar, sem custo).

## Dashboard executivo (dados)

**https://lojinha.manuelbravo.com.br/dashboard.html** (botão *📊 Dashboard executivo* na lojinha)

```
 Sales (Orders, OrderItems) ─┐  carga incremental a cada 60 s:      ┌ Analytics (star schema) ┐
                             ├─ rowversion + MIN_ACTIVE_ROWVERSION, ─► dw.FactOrder/Line       ├─► GET /analytics/dashboard ─► APIM ─► painel
 Payments (Payments) ────────┘  MERGE idempotente, sp_getapplock    │ dw.FactPayment, DimDate │
                                                                    └ etl.Watermark, etl.Run  ┘
```

- **KPIs com o período anterior:** TPV, pedidos pagos, ticket médio, conversão, aprovação,
  tempo até pagar (p50/p95), clientes únicos e cancelamento, mais um resumo em uma frase.
- **Gráficos:** TPV diário com a taxa de aprovação, funil, produtos, média por dia da semana,
  status e reconciliação (pagamentos que ficaram `Unknown` e foram resolvidos).
- **Qualidade e origem dos dados:** frescor de cada fonte, completude (origem × warehouse) e
  consistência entre pedidos e pagamentos.
- **Definições** de cada métrica na tela e em [`docs/analytics/metricas.md`](docs/analytics/metricas.md).
- **Histórico sintético:** 90 dias gerados para a demonstração, **só no warehouse** e marcados
  (`IsSynthetic`); a chave na tela mostra só os pedidos reais. Um pedido feito na lojinha aparece
  no painel em até um minuto.

Decisões e alternativas (consulta direta, Service Bus, CDC, Fabric) no
[ADR 0017](docs/adr/0017-analytics-star-schema-e-carga-incremental.md).

## Testar na nuvem (Postman / Insomnia)

Importe [`docs/postman/payments-lab.postman_collection.json`](docs/postman/payments-lab.postman_collection.json)
(Postman: *Import*; Insomnia: *Import* → formato Postman) e ajuste a variável `baseUrl` para
o IP do ingress. A collection tem quatro pastas, na ordem de uma demonstração: health, pedido
completo (`PendingPayment` → `Paid`), idempotência e validações, cada requisição com testes.

## Como rodar localmente

Pré-requisitos: .NET 10 SDK e Docker Desktop.

### Configuração inicial (uma vez por máquina)

Nenhuma senha fica no repositório. Antes de subir pela primeira vez:

1. Crie o arquivo `.env` a partir do exemplo e defina a senha do SQL Server local
   (mínimo de 8 caracteres, com maiúsculas, minúsculas, números e símbolos):

   ```powershell
   Copy-Item .env.example .env
   # edite o .env: MSSQL_SA_PASSWORD=<sua-senha>
   ```

2. Guarde as connection strings das APIs no `dotnet user-secrets`, usando a **mesma senha**.
   Cada API tem o **seu próprio banco** no mesmo SQL Server local (`Payments` e `Sales`):

   ```powershell
   dotnet user-secrets set "ConnectionStrings:Payments" "Server=localhost,1433;Database=Payments;User Id=sa;Password=<sua-senha>;TrustServerCertificate=True" --project src/Payments.Api
   dotnet user-secrets set "ConnectionStrings:Sales" "Server=localhost,1433;Database=Sales;User Id=sa;Password=<sua-senha>;TrustServerCertificate=True" --project src/Sales.Api
   ```

   Os segredos ficam no seu perfil do Windows (`%APPDATA%\Microsoft\UserSecrets\`), fora do repositório.
   Sem eles, as APIs sobem com armazenamento **em memória** e avisam isso no log.

### Subir

```powershell
dotnet tool restore        # instala o dotnet-ef na versão do repositório
docker compose up -d       # sobe o SQL Server e o emulador do Service Bus
dotnet run --project src/Payments.Api   # http://localhost:5125
dotnet run --project src/Sales.Api      # http://localhost:5163 (outro terminal)
```

Em Development, cada API aplica as próprias migrations ao subir. Use os arquivos
`src/Payments.Api/Payments.Api.http` e `src/Sales.Api/Sales.Api.http` para chamar os endpoints.
Crie um pedido na Sales: em poucos segundos ele passa de `PendingPayment` a `Paid`.

Para trocar a senha depois que o banco já foi criado, apague o volume (`docker compose down -v`),
atualize o `.env` e os user-secrets e suba de novo. Os dados locais são perdidos.

### Testes

```powershell
dotnet test PaymentsPlatform.slnx
```

O Docker precisa estar rodando (os testes de integração sobem SQL Server e Service Bus).
Detalhes na seção [Testes](#testes).

### Nova migration

```powershell
dotnet ef migrations add <Nome> --project src/Payments.Api --output-dir Features/Payments/Persistence/Migrations
dotnet ef migrations add <Nome> --project src/Sales.Api --output-dir Features/Orders/Persistence/Migrations
```

## Mensageria em detalhe

**Outbox (nas duas APIs).** A mudança de estado e a mensagem são gravadas **na mesma
transação** (tabela `OutboxMessages` de cada banco); um worker publica as pendentes:

- broker fora do ar: a mensagem fica pendente e é tentada de novo (espera dobra a cada falha, até 5 min);
- vários pods: cada um reserva o seu lote (`UPDLOCK, READPAST`), sem pegar a mesma mensagem;
- queda entre publicar e marcar como enviada: a mensagem sai de novo com o **mesmo** `MessageId`.

**Consumidores.**

| Fila | Quem consome | Regra |
|---|---|---|
| `payment-requests` | Payments | mesmo fluxo do `POST /payments`, com a chave `order-<id>` da mensagem: **mensagem repetida não cobra de novo**. Paid/Failed grava `PaymentCompleted`/`PaymentFailed` no outbox; Unknown espera a reconciliação, que grava o resultado quando resolver |
| `payment-results` | Sales | pedido `PendingPayment` vira `Paid` ou `PaymentFailed`; resultado repetido é ignorado; pedido cancelado não é "ressuscitado" (log para ação manual) |

**Erros.** Mensagem malformada ou com dados inválidos vai direto para a **dead-letter**
(motivo `Rejected`), sem travar a fila. Erro passageiro (ex.: banco fora) devolve a mensagem
para a fila; depois de 10 entregas, o próprio Service Bus a manda para a dead-letter.

**Local.** O `docker compose` sobe o **emulador do Service Bus** (filas em
`deploy/servicebus-emulator/Config.json`); as APIs usam a connection string do emulador do
`appsettings.Development.json` (a chave `SAS_KEY_VALUE` é fixa e pública, só existe no emulador).
Sem Service Bus configurado, as APIs sobem normalmente e avisam no log que as mensagens
ficam pendentes no outbox.

## Observabilidade

OpenTelemetry nas duas APIs, exportando para o **Application Insights** (`appi-payments-<amb>`),
sem chave: só aceita telemetria autenticada pelo Microsoft Entra.

- **Um pedido = um trace**, mesmo atravessando o outbox e as filas:

  ```
  sales-api     POST /orders → SQL → outbox publish PaymentRequested → Service Bus
  payments-api  consome → SQL → outbox publish PaymentCompleted → Service Bus
  sales-api     consome o resultado → SQL (pedido Paid)
  ```

  No portal: Application Insights → **Transaction search** → abrir um `POST /orders`.

- **Métricas de negócio** (painel *Payments lab* em Azure Monitor → Workbooks):
  pagamentos e pedidos por status, mensagens publicadas, falhas de publicação, dead-letters
  e pagamentos parados (quantidade e idade do mais antigo).
- **Idempotência rastreável:** cada requisição e mensagem leva `idempotency.key`, `idempotency.outcome`
  (`created`, `replayed`, `rejected`, …), `order.id` e `payment.id` (nunca o payload). Prova, por chave,
  que várias tentativas viraram um único pedido:

  ```kusto
  AppRequests
  | where Name == "POST /orders"
  | extend Chave = tostring(Properties["idempotency.key"]), Pedido = tostring(Properties["order.id"]),
           Resultado = tostring(Properties["idempotency.outcome"])
  | summarize Requisicoes = count(), Pedidos = dcount(Pedido), Resultados = make_set(Resultado) by Chave
  | where Requisicoes > 1
  ```

- **Alerta:** pagamento parado em Processing/Unknown há mais de 1 hora (precisa de
  `ALERT_EMAIL` no deploy da infraestrutura).
- **Custo:** teto diário de ingestão de 0,5 GB e retenção de 30 dias.

Para enviar telemetria das APIs rodando localmente (opcional), guarde a connection string do
Application Insights nos user-secrets das duas APIs (a sua conta precisa do papel
*Monitoring Metrics Publisher* no Application Insights):

```powershell
dotnet user-secrets set "APPLICATIONINSIGHTS_CONNECTION_STRING" "<connection string>" --project src/Payments.Api
dotnet user-secrets set "APPLICATIONINSIGHTS_CONNECTION_STRING" "<connection string>" --project src/Sales.Api
```

Sem ela, a telemetria fica desligada.

## Imagens Docker

Na raiz do repositório (o contexto do build é a raiz):

```powershell
docker build -f src/Payments.Api/Dockerfile -t payments-api:local .
docker build -f src/Sales.Api/Dockerfile -t sales-api:local .

# Payments em container, usando o SQL Server do docker compose
docker run --rm -p 8081:8080 -e "ConnectionStrings__Payments=Server=host.docker.internal,1433;Database=Payments;User Id=sa;Password=<sua-senha>;TrustServerCertificate=True" payments-api:local
```

As imagens rodam como usuário não-root, sem SDK e sem código-fonte.
Probes: `GET /health/live` (processo de pé) e `GET /health/ready` (verifica o banco e, na
Payments, se a chave do provedor foi carregada; 503 se o banco estiver fora).

## Repositório público (GitHub)

Espelho público: **https://github.com/Bravodin/payments-lab**

O repositório de trabalho continua no Azure DevOps. A cada merge na `main`, o pipeline
`deploy/github/azure-pipelines.github-sync.yml` roda `deploy/github/sync.sh`, que:

1. remove de **todo o histórico** arquivos que não devem ser públicos (um log de debug antigo
   com o ID da assinatura e um JSON gerado pelo Bicep);
2. envia a `main` limpa ao GitHub.

A limpeza é determinística: o mesmo histórico gera sempre os mesmos commits, então cada
sincronização só acrescenta o que é novo. O envio não usa `--force`: se algo divergir, ele
falha em vez de sobrescrever o que está publicado.

Configuração única: criar o pipeline a partir do YAML acima e a variável secreta
`GITHUB_TOKEN` (token *fine-grained* do GitHub, só para esse repositório, com
*Contents: Read and write*).


## CI/CD

`azure-pipelines.yml`, a cada merge na `main`:

1. **CI**: build (avisos como erros), todos os testes e as imagens `payments-api`,
   `payments-migrations` e `sales-api`, publicadas no ACR com a tag igual ao commit.
2. **Deploy dev** automático: Job de migrations e, depois, a API (`deploy/deploy.sh`).
3. **Deploy qa e prod**: com aprovação nos Environments do Azure DevOps (ignorados se o
   ambiente não estiver provisionado).

Em PR, roda só o CI (política de build validation da `main`).

A infraestrutura (Bicep, pipeline de infra, custos, como subir e derrubar ambientes) está em
[`infrastructure/README.md`](infrastructure/README.md).

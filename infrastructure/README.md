# Infraestrutura (Bicep)

## Estrutura

- `main.bicep`: ponto de entrada, no escopo da assinatura. Cria o resource group do ambiente.
- `modules/workload.bicep`: recursos de um ambiente, dentro do resource group.
- `modules/network.bicep`: VNet com as subnets `snet-aks` e `snet-private-endpoints`.
- `modules/sql.bicep`: Azure SQL (serverless), private endpoint e DNS privado.
- `shared.bicep` + `modules/acr.bicep`: recursos comuns a todos os ambientes (Azure Container Registry).
- `environments/`: um `.bicepparam` por ambiente (dev, qa, prod) e o `shared.bicepparam`.
- `azure-pipelines.infra.yml`: pipeline manual de what-if, deploy e destroy.

## O que cada ambiente tem

| Recurso | Detalhe |
|---|---|
| VNet `vnet-payments-<amb>` | dev 10.10.0.0/16, qa 10.20.0.0/16, prod 10.30.0.0/16 |
| Subnet `snet-aks` | /22, para os nós do AKS (work item 46) |
| Subnet `snet-private-endpoints` | /24, para SQL e, depois, Key Vault e Service Bus |
| Azure SQL `sql-payments-<amb>-<sufixo>` | acesso público **desligado**; login **só** pelo Microsoft Entra (sem usuário/senha SQL) |
| Banco `Payments` | serverless, pausa sozinho quando ocioso (dev/qa: 1 vCore, 60 min; prod: 2 vCores, 120 min) |
| Private endpoint + zona `privatelink.database.windows.net` | dentro da VNet, o nome do servidor resolve para o IP privado |

Como o SQL não tem acesso público, **nem o seu computador nem os agentes do Azure Pipelines
conectam nele**. Só o que estiver dentro da VNet (o AKS, no work item 46). Por isso as
migrations são aplicadas por um Job dentro do cluster, usando o migration bundle que o
pipeline de CI publica (artefato `payments-migrations`).

## Recursos compartilhados (`shared`)

| Recurso | Detalhe |
|---|---|
| Resource group `rg-payments-shared` | um só para todos os ambientes |
| Azure Container Registry `acrpayments<sufixo>` | SKU Basic; **sem usuário admin**: o pipeline publica com a identidade da service connection e o AKS baixa com a identidade dele (AcrPull, work item 46) |

A mesma imagem (tag = commit) é promovida de dev para qa e prod, por isso o registry é único.
O nome é estável por assinatura; o pipeline de CI o tem na variável `acrName`.

```powershell
az deployment sub create --location brazilsouth --parameters infrastructure/environments/shared.bicepparam
```

## Administrador do SQL

O administrador Microsoft Entra do SQL vem de variáveis de ambiente, para não versionar IDs:

| Variável | Valor |
|---|---|
| `SQL_ADMIN_LOGIN` | nome de exibição do usuário ou grupo |
| `SQL_ADMIN_OBJECT_ID` | Object ID do usuário ou grupo |
| `SQL_ADMIN_TYPE` | `User` (padrão) ou `Group` |

## Rodando localmente

Na raiz do repositório, logado com `az login`:

```powershell
# administrador do SQL = você
$env:SQL_ADMIN_LOGIN     = az ad signed-in-user show --query displayName -o tsv
$env:SQL_ADMIN_OBJECT_ID = az ad signed-in-user show --query id -o tsv

# validar
az bicep lint --file infrastructure/main.bicep

# ver o que mudaria, sem aplicar
az deployment sub what-if --location brazilsouth --parameters infrastructure/environments/dev.bicepparam

# subir
az deployment sub create --location brazilsouth --parameters infrastructure/environments/dev.bicepparam

# derrubar (para não consumir créditos)
az group delete --name rg-payments-dev --yes
```

## Pipeline de infraestrutura (configuração única)

1. **Service connection** (Project settings > Service connections > New):
   - Tipo **Azure Resource Manager**, autenticação **Workload Identity federation (automatic)**
   - Escopo: assinatura (sem resource group, porque o pipeline cria e apaga resource groups)
   - Nome: `sc-payments-azure`
2. **Pipeline** (Pipelines > New pipeline > Azure Repos Git > Existing YAML):
   arquivo `/infrastructure/azure-pipelines.infra.yml`. Renomeie para `payments-infra`.
3. **Variáveis do pipeline** (Edit > Variables): `SQL_ADMIN_LOGIN` e `SQL_ADMIN_OBJECT_ID`
   (os mesmos valores do uso local; não são secretos).
4. **Environments** (Pipelines > Environments): `payments-dev`, `payments-qa`, `payments-prod` e `payments-shared`.
   Em qa, prod e shared, adicione **Approvals and checks > Approvals** para exigir aprovação manual.
   (Se não existirem, o primeiro run cria, sem aprovação.)

## Subir, testar, derrubar

Pelo pipeline `payments-infra` > **Run pipeline**, escolhendo **Ambiente** e **Ação**:

| Ação | O que faz |
|---|---|
| `whatif` | mostra o que mudaria |
| `deploy` | what-if e, em seguida (após aprovação, se configurada), o deploy |
| `destroy` | apaga o resource group do ambiente inteiro |

Custo com pouco uso: o banco pausa sozinho; o que corre direto é o private endpoint
(cerca de R$ 1,50 por dia por ambiente). Derrube os ambientes que não estiver usando.

## Verificar o isolamento

```powershell
# deve retornar Disabled
az sql server show -g rg-payments-dev -n <servidor> --query publicNetworkAccess -o tsv

# registro do DNS privado: deve apontar para um IP 10.x.4.x
az network private-dns record-set a list -g rg-payments-dev -z privatelink.database.windows.net -o table
```

## AKS e deploy (work item 46)

Cada ambiente ganha um AKS (`aks-payments-<amb>`) na `snet-aks`:

| Item | Detalhe |
|---|---|
| Nós | 4 × `Standard_D2as_v4`: os componentes do AKS e os add-ons de monitoramento (Container Insights, Managed Prometheus) ocupam boa parte de 2 nós. O AKS não aceita família B nesta assinatura |
| Rede | Azure CNI Overlay: nós na `snet-aks`, pods em 192.168.0.0/16 |
| Imagens | identidade dos nós com **AcrPull** no ACR compartilhado |
| Ingress | add-on App Routing (NGINX gerenciado), IP público |
| Identidades | **Workload Identity**: `id-payments-<amb>-api` (API) e `id-payments-sql-migrator-<amb>` (Job de migrations, em `rg-payments-shared`) |

### Acesso ao SQL sem senha

- Administrador do SQL: grupo do Entra **`sg-payments-sql-admins`**, com as pessoas e as
  identidades `id-payments-sql-migrator-*` como membros (inclusão feita uma vez, fora do Bicep).
- O Job de migrations (admin via grupo) aplica as migrations e cria o usuário da API
  (`deploy/migrations/grant-api-user.sql`) só com `db_datareader` e `db_datawriter`:
  a API não altera o schema.

Variáveis do pipeline de infraestrutura (e para uso local):

| Variável | Valor |
|---|---|
| `SQL_ADMIN_LOGIN` | `sg-payments-sql-admins` |
| `SQL_ADMIN_OBJECT_ID` | Object ID do grupo (`az ad group show -g sg-payments-sql-admins --query id -o tsv`) |
| `SQL_ADMIN_TYPE` | `Group` |

### Deploy

O pipeline principal (`azure-pipelines.yml`) faz, a cada merge na `main`:
CI → imagens no ACR (`payments-api`, `payments-migrations`, `sales-api`) → deploy em dev →
qa → prod (aprovação nos Environments). Ambiente sem cluster é ignorado com aviso.

O deploy (`deploy/deploy.sh <amb> <tag>`, também roda local com `az` + `kubectl`):

1. Job `payments-migrations`: se falhar, o deploy para e a versão anterior da API continua no ar.
2. API com 2 réplicas, rolling update sem indisponibilidade (`maxUnavailable: 0`).
   Se as novas réplicas não ficarem prontas (`/health/ready`), faz `rollout undo`.

Rollback manual: rodar o deploy com a tag (commit) anterior.

### Custo

Os 4 nós custam ~R$ 60/dia. Sem uso, desligue o cluster (para de cobrar as VMs):

```powershell
az aks stop  -g rg-payments-dev -n aks-payments-dev
az aks start -g rg-payments-dev -n aks-payments-dev
```

## Key Vault (work item 47)

Cada ambiente tem um cofre `kvpayments<amb><sufixo>`:

| Item | Detalhe |
|---|---|
| Acesso | **público desligado**: só pelo private endpoint na `snet-private-endpoints` (DNS `privatelink.vaultcore.azure.net`) |
| Permissões | Azure RBAC; a identidade da API tem **Key Vault Secrets User** (só lê segredos) |
| Segredo | `PaymentProvider--ApiKey` → configuração `PaymentProvider:ApiKey` na API |
| Na API | `KeyVault__Uri` no Deployment; a API lê o cofre na partida com o Workload Identity (sem credencial nova). Cofre inacessível = a API não sobe e o rollout faz rollback |
| Localmente | não há cofre: `dotnet user-secrets set "PaymentProvider:ApiKey" "<valor>" --project src/Payments.Api` |

O segredo é criado pelo próprio Bicep (via Azure Resource Manager, que funciona mesmo com o
acesso público desligado) com um **valor de demonstração gerado a cada deploy**. Com um
provedor real, a chave seria gravada por quem a possui, de dentro da rede, e o Bicep deixaria
de criá-la.

Para conferir se a API carregou a chave (sem expor o valor): `GET /health/ready` responde
`Healthy`; sem a chave, `Degraded`.

Soft delete: um cofre apagado fica 7 dias na "lixeira" e impediria recriar outro com o mesmo
nome. O `destroy` do pipeline de infraestrutura remove da lixeira os cofres do ambiente.

## Observabilidade (work item 51)

| Recurso | Detalhe |
|---|---|
| Log Analytics `log-payments-<amb>` | retenção de 30 dias, **teto diário de 0,5 GB** (a ingestão para até o dia seguinte) |
| Application Insights `appi-payments-<amb>` | baseado no workspace; **autenticação local desligada** (só Entra) |
| Permissão | a identidade da API tem *Monitoring Metrics Publisher* no Application Insights |
| Workbook *Payments lab* | pagamentos e pedidos por status, mensageria, pagamentos parados, requisições |
| Alerta | pagamento parado em Processing/Unknown há mais de 60 min (só com `ALERT_EMAIL`) |

O alerta só é criado se a variável `ALERT_EMAIL` estiver definida no deploy (localmente ou
como variável do pipeline de infraestrutura). O e-mail não fica no repositório.

```powershell
$env:ALERT_EMAIL = "<seu-email>"
az deployment sub create --location brazilsouth --parameters infrastructure/environments/dev.bicepparam
```

## Borda: lojinha e API Management

| Recurso | Detalhe |
|---|---|
| Static Web App `swa-payments-<amb>-storefront` | lojinha (Free, sem VM), em `eastus2` (servida por CDN global) |
| Domínio próprio | `lojinha.manuelbravo.com.br`: CNAME no DNS do domínio + `az staticwebapp hostname set` (certificado HTTPS gerenciado) |
| API Management `apim-payments-<amb>-<sufixo>` | Consumption; HTTPS na frente do ingress (`/api/orders`, `/api/payments`), CORS só para as origens da lojinha |

Variáveis do deploy (localmente ou no pipeline de infraestrutura):

| Variável | Uso |
|---|---|
| `API_BACKEND_URL` | URL do ingress do AKS (ex.: `http://74.163.162.60`). Vazia = sem API Management |
| `STOREFRONT_DOMAIN` | domínio próprio da lojinha, liberado no CORS (ex.: `lojinha.manuelbravo.com.br`) |
| `APIM_PUBLISHER_EMAIL` | e-mail de avisos do API Management (padrão `admin@example.com`) |

## Fábrica de agentes: Microsoft Foundry (work item 52)

Com `deployAi = true` (só em dev), o `main.bicep` cria o resource group `rg-payments-ai-dev` com o módulo `modules/foundry.bicep`:

| Recurso | Detalhe |
|---|---|
| Foundry (`Microsoft.CognitiveServices/accounts`, kind `AIServices`) | Brazil South; **sem chave** (`disableLocalAuth`): acesso só por Microsoft Entra ID |
| Projeto `proj-payments-dev-agents` | onde nascem os agentes (suporte, operações) |
| Modelos `gpt-4.1-mini` (agentes) e `gpt-5-mini` (juiz da avaliação), GlobalStandard, 50K tokens/min cada | só modelos com cota já liberada (o `gpt-5.4-mini` tem cota zero); lista no parâmetro `models` |
| Papel **Foundry User** para o grupo de administradores e para a identidade do pipeline (`PIPELINE_SP_OBJECT_ID`) | cria, avalia e executa agentes sem administrar o recurso |

Custo parado: zero (paga só por token usado). Resource group separado: dá para apagar a fábrica sem tocar nas APIs.

Teste rápido com o seu login do Entra (sem chave):

```bash
TOKEN=$(az account get-access-token --resource https://cognitiveservices.azure.com --query accessToken -o tsv)
curl -s https://<conta>.openai.azure.com/openai/v1/chat/completions \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"model":"gpt-5-mini","messages":[{"role":"user","content":"Responda apenas: Foundry ok"}]}'
```

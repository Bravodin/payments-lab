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

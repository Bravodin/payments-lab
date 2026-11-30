\# Azure Payments Platform



Plataforma de pagamentos com duas APIs .NET 10 (Sales e Payments) em AKS, 100% Azure:

Azure Repos, Azure Pipelines, Bicep, Key Vault, Service Bus e Azure SQL.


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

Para trocar a senha depois que o banco já foi criado, apague o volume (`docker compose down -v`),
atualize o `.env` e o user-secret e suba de novo. Os dados locais são perdidos.

Testes (os de banco sobem um SQL Server próprio via Testcontainers, então o Docker precisa estar rodando):

```powershell
dotnet test PaymentsPlatform.slnx
```

Nova migration:

```powershell
dotnet ef migrations add <Nome> --project src/Payments.Api --output-dir Features/Payments/Persistence/Migrations
```

## Mensageria (Service Bus + outbox)

Ao criar um pedido, a Sales grava **na mesma transação** o pedido e a mensagem
`PaymentRequested` (tabela `OutboxMessages` do banco `Sales`). Um worker da própria Sales
publica as mensagens pendentes na fila `payment-requests` do Service Bus:

- broker fora do ar: a mensagem fica pendente e é tentada de novo (espera dobra a cada falha, até 5 min);
- vários pods: cada um reserva o seu lote (`UPDLOCK, READPAST`), sem pegar a mesma mensagem;
- queda entre publicar e marcar como enviada: a mensagem sai de novo com o **mesmo** `MessageId`
  e a mesma chave de idempotência (`order-<id>`), e o consumidor trata a repetição.

Localmente, o `docker compose` sobe o **emulador do Service Bus** (filas em
`deploy/servicebus-emulator/Config.json`), e a Sales usa a connection string do emulador que
está no `appsettings.Development.json` (a chave `SAS_KEY_VALUE` é fixa e pública, só existe
no emulador). No Azure, a conexão será por Workload Identity, sem chave.

Sem Service Bus configurado, a Sales sobe normalmente e avisa no log que as mensagens ficam
pendentes no outbox.

## Imagens Docker

Na raiz do repositório (o contexto do build é a raiz):

```powershell
docker build -f src/Payments.Api/Dockerfile -t payments-api:local .
docker build -f src/Sales.Api/Dockerfile -t sales-api:local .

# Payments em container, usando o SQL Server do docker compose
docker run --rm -p 8081:8080 -e "ConnectionStrings__Payments=Server=host.docker.internal,1433;Database=Payments;User Id=sa;Password=<sua-senha>;TrustServerCertificate=True" payments-api:local
```

Probes: `GET /health/live` (processo de pé) e `GET /health/ready` (Payments: verifica o banco; 503 se estiver fora).

O pipeline de CI gera as duas imagens em todo build e as publica no Azure Container Registry
a partir da `main`, com a tag igual ao commit.

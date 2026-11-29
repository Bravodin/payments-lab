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

2. Guarde a connection string da API no `dotnet user-secrets`, usando a **mesma senha**:

   ```powershell
   dotnet user-secrets set "ConnectionStrings:Payments" "Server=localhost,1433;Database=Payments;User Id=sa;Password=<sua-senha>;TrustServerCertificate=True" --project src/Payments.Api
   ```

   O segredo fica no seu perfil do Windows (`%APPDATA%\Microsoft\UserSecrets\`), fora do repositório.
   Sem ele, a API sobe com armazenamento **em memória** e avisa isso no log.

### Subir

```powershell
dotnet tool restore        # instala o dotnet-ef na versão do repositório
docker compose up -d       # sobe o SQL Server local
dotnet run --project src/Payments.Api
```

Em Development, a API aplica as migrations ao subir. Use `src/Payments.Api/Payments.Api.http` para chamar os endpoints.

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

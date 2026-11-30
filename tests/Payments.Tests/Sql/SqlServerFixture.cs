using Microsoft.EntityFrameworkCore;
using Payments.Api.Features.Payments.Persistence;
using Testcontainers.MsSql;

namespace Payments.Tests.Sql;

// Sobe um SQL Server de verdade no Docker, uma vez para todos os testes da coleção,
// e aplica as migrations do projeto (assim os testes também validam as migrations).
public sealed class SqlServerFixture : IAsyncLifetime
{
    // Mesma imagem do docker-compose.yml.
    private readonly MsSqlContainer _container =
        new MsSqlBuilder("mcr.microsoft.com/mssql/server:2025-latest")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public PaymentsDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<PaymentsDbContext>().UseSqlServer(ConnectionString).Options);

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using var db = CreateContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();
}

[CollectionDefinition(Name)]
public sealed class SqlServerTests : ICollectionFixture<SqlServerFixture>, ICollectionFixture<ServiceBus.ServiceBusFixture>
{
    public const string Name = "SqlServer";
}

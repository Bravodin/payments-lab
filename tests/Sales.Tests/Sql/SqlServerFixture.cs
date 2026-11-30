using Microsoft.EntityFrameworkCore;
using Sales.Api.Features.Orders.Persistence;
using Testcontainers.MsSql;

namespace Sales.Tests.Sql;

// SQL Server real no Docker, compartilhado pelos testes da coleção, com as migrations aplicadas.
public sealed class SqlServerFixture : IAsyncLifetime
{
    private readonly MsSqlContainer _container =
        new MsSqlBuilder("mcr.microsoft.com/mssql/server:2025-latest")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public SalesDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<SalesDbContext>().UseSqlServer(ConnectionString).Options);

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

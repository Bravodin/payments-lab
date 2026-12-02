using Analytics.Api.Features.Elt;
using Analytics.Api.Features.Warehouse;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Payments.Api.Features.Payments.Persistence;
using Sales.Api.Features.Orders.Persistence;
using Testcontainers.MsSql;

namespace Analytics.Tests;

// Um SQL Server real com os três bancos: Sales e Payments com as migrations reais das APIs
// (as fontes) e Analytics com as do warehouse. Cada teste começa com tudo vazio (ResetAsync).
public sealed class WarehouseFixture : IAsyncLifetime
{
    private readonly MsSqlContainer _container =
        new MsSqlBuilder("mcr.microsoft.com/mssql/server:2025-latest").Build();

    public string Sales => Database("Sales");

    public string Payments => Database("Payments");

    public string Analytics => Database("Analytics");

    public IConfiguration Configuration => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Sales"] = Sales,
            ["ConnectionStrings:Payments"] = Payments,
            ["ConnectionStrings:Analytics"] = Analytics,
        })
        .Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await using (var sales = new SalesDbContext(new DbContextOptionsBuilder<SalesDbContext>().UseSqlServer(Sales).Options))
        {
            await sales.Database.MigrateAsync();
        }

        await using (var payments = new PaymentsDbContext(new DbContextOptionsBuilder<PaymentsDbContext>().UseSqlServer(Payments).Options))
        {
            await payments.Database.MigrateAsync();
        }

        await using var analytics = new AnalyticsDbContext(new DbContextOptionsBuilder<AnalyticsDbContext>().UseSqlServer(Analytics).Options);
        await analytics.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();

    public EltJob Job(TimeProvider clock, int batchSize = 2) =>
        new(Configuration, Options.Create(new EltOptions { BatchSize = batchSize }), clock, NullLogger<EltJob>.Instance);

    public async Task ResetAsync()
    {
        await ExecuteAsync(Analytics, """
            DELETE dw.FactOrderLine; DELETE dw.FactPayment; DELETE dw.FactOrder; DELETE dw.DimDate;
            DELETE etl.Watermark; DELETE etl.Run;
            """);
        await ExecuteAsync(Sales, "DELETE dbo.OrderItems; DELETE dbo.Orders;");
        await ExecuteAsync(Payments, "DELETE dbo.Payments;");
    }

    public Task InsertOrderAsync(Guid id, string status, DateTimeOffset createdAt, params (string Sku, int Quantity, decimal Price)[] items) =>
        InsertOrderAsync(id, Guid.NewGuid(), status, createdAt, items);

    public Task InsertOrderAsync(Guid id, Guid customerId, string status, DateTimeOffset createdAt, params (string Sku, int Quantity, decimal Price)[] items) =>
        ExecuteAsync(Sales, $"""
            INSERT dbo.Orders (Id, IdempotencyKey, CustomerId, Total, Currency, Status, CreatedAt, UpdatedAt)
            VALUES (@id, CONVERT(nvarchar(36), @id), @customer, @total, 'BRL', @status, @at, @at);
            {string.Join("\n", items.Select((_, i) =>
                $"INSERT dbo.OrderItems (OrderId, Sku, Quantity, UnitPrice) VALUES (@id, @sku{i}, @q{i}, @p{i});"))}
            """,
            [
                new("@id", id), new("@customer", customerId), new("@status", status), new("@at", createdAt),
                new("@total", items.Sum(i => i.Quantity * i.Price)),
                .. items.SelectMany((item, i) => new SqlParameter[] { new($"@sku{i}", item.Sku), new($"@q{i}", item.Quantity), new($"@p{i}", item.Price) }),
            ]);

    public Task SetOrderStatusAsync(Guid id, string status, DateTimeOffset at) =>
        ExecuteAsync(Sales, "UPDATE dbo.Orders SET Status = @status, UpdatedAt = @at WHERE Id = @id;",
            [new("@id", id), new("@status", status), new("@at", at)]);

    public Task InsertPaymentAsync(Guid id, Guid orderId, string status, decimal amount, DateTimeOffset createdAt) =>
        ExecuteAsync(Payments, """
            INSERT dbo.Payments (Id, IdempotencyKey, OrderId, Amount, Currency, Status, CreatedAt, UpdatedAt)
            VALUES (@id, CONVERT(nvarchar(36), @id), @order, @amount, 'BRL', @status, @at, @at);
            """,
            [new("@id", id), new("@order", orderId), new("@status", status), new("@amount", amount), new("@at", createdAt)]);

    public Task SetPaymentStatusAsync(Guid id, string status, DateTimeOffset at) =>
        ExecuteAsync(Payments, "UPDATE dbo.Payments SET Status = @status, UpdatedAt = @at WHERE Id = @id;",
            [new("@id", id), new("@status", status), new("@at", at)]);

    public static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return (T)Convert.ChangeType((await command.ExecuteScalarAsync())!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static async Task ExecuteAsync(string connectionString, string sql, SqlParameter[]? parameters = null)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddRange(parameters ?? []);
        await command.ExecuteNonQueryAsync();
    }

    private string Database(string name) =>
        new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = name }.ConnectionString;
}

[CollectionDefinition(Name)]
public sealed class WarehouseTests : ICollectionFixture<WarehouseFixture>
{
    public const string Name = "Warehouse";
}

// Relógio controlado pelo teste.
public sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

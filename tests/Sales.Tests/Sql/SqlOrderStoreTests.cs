using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Orders.Outbox;
using Sales.Api.Features.Orders.Persistence;

namespace Sales.Tests.Sql;

[Collection(SqlServerTests.Name)]
public sealed class SqlOrderStoreTests(SqlServerFixture sql)
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PersistsOrderWithItems()
    {
        var order = NewOrder(NewKey());

        await using (var db = sql.CreateContext())
        {
            await new SqlOrderStore(db).GetOrAddAsync(order, PaymentRequested.ToOutbox(order, Now));
        }

        await using var check = sql.CreateContext();
        var loaded = await new SqlOrderStore(check).FindByIdAsync(order.Id);

        Assert.NotNull(loaded);
        Assert.Equal(26m, loaded.Total);
        Assert.Equal("BRL", loaded.Currency);
        Assert.Equal(OrderStatus.PendingPayment, loaded.Status);
        Assert.Equal(["SKU-1", "SKU-2"], loaded.Items.Select(i => i.Sku));
        Assert.Equal(10.50m, loaded.Items[0].UnitPrice);
    }

    [Fact]
    public async Task ConcurrentInsertsWithSameKeyCreateOneOrder()
    {
        var key = NewKey();
        var request = Request();

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            await using var db = sql.CreateContext();
            var candidate = new Order(Guid.NewGuid(), key, request, Now);
            var (order, created) = await new SqlOrderStore(db).GetOrAddAsync(candidate, PaymentRequested.ToOutbox(candidate, Now));
            return (order.Id, created);
        }));

        Assert.Single(results, r => r.created);
        Assert.Single(results.Select(r => r.Id).Distinct());

        await using var check = sql.CreateContext();
        Assert.Equal(1, await check.Orders.CountAsync(o => o.IdempotencyKey == key));
    }

    [Fact]
    public async Task ConcurrentUpdateFailsInsteadOfOverwriting()
    {
        var order = NewOrder(NewKey());
        await using (var db = sql.CreateContext())
        {
            await new SqlOrderStore(db).GetOrAddAsync(order, PaymentRequested.ToOutbox(order, Now));
        }

        await using var dbA = sql.CreateContext();
        await using var dbB = sql.CreateContext();
        var orderA = await dbA.Orders.SingleAsync(o => o.Id == order.Id);
        var orderB = await dbB.Orders.SingleAsync(o => o.Id == order.Id);

        // Resultado do pagamento chega enquanto o cliente cancela.
        orderA.MarkPaid(Now);
        await new SqlOrderStore(dbA).UpdateAsync(orderA);

        orderB.Cancel(Now);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => new SqlOrderStore(dbB).UpdateAsync(orderB));

        await using var check = sql.CreateContext();
        Assert.Equal(OrderStatus.Paid, (await check.Orders.SingleAsync(o => o.Id == order.Id)).Status);
    }

    [Fact]
    public async Task TwoApiInstancesWithSameKeyCreateOneOrder()
    {
        await using var podA = CreateApi();
        await using var podB = CreateApi();
        using var clientA = podA.CreateClient();
        using var clientB = podB.CreateClient();
        var key = NewKey();

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            PostAsync(i % 2 == 0 ? clientA : clientB, key, Request())));

        var ids = new HashSet<string?>();
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.True(response.IsSuccessStatusCode, $"Status: {response.StatusCode}");
                ids.Add((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString());
            }
        }

        Assert.Single(ids);
    }

    private WebApplicationFactory<Program> CreateApi() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseEnvironment("Testing")
            .UseSetting("ConnectionStrings:Sales", sql.ConnectionString));

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string key, CreateOrderRequest body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/orders", UriKind.Relative))
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static readonly Guid CustomerId = Guid.NewGuid();

    private static CreateOrderRequest Request() => new(
        CustomerId,
        [new CreateOrderItem("SKU-1", 2, 10.50m), new CreateOrderItem("SKU-2", 1, 5m)],
        26m,
        "BRL");

    private static Order NewOrder(string key) => new(Guid.NewGuid(), key, Request(), Now);

    private static string NewKey() => $"test-{Guid.NewGuid():N}";
}

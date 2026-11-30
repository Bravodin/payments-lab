using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Sales.Api.Features.Orders.Persistence;

// Usada só pelas ferramentas do EF (migrations add / bundle), sem subir a API.
internal sealed class SalesDbContextFactory : IDesignTimeDbContextFactory<SalesDbContext>
{
    private const string PlaceholderConnectionString = "Server=localhost;Database=Sales;TrustServerCertificate=True";

    public SalesDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .AddUserSecrets(typeof(SalesDbContextFactory).Assembly, optional: true)
            .AddEnvironmentVariables()
            .Build();

        var options = new DbContextOptionsBuilder<SalesDbContext>()
            .UseSqlServer(configuration.GetConnectionString("Sales") ?? PlaceholderConnectionString)
            .Options;

        return new SalesDbContext(options);
    }
}

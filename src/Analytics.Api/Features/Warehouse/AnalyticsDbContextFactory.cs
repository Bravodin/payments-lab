using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Analytics.Api.Features.Warehouse;

// Usado só pelo "dotnet ef" (migrations e bundle): a conexão real vem na execução.
public sealed class AnalyticsDbContextFactory : IDesignTimeDbContextFactory<AnalyticsDbContext>
{
    public AnalyticsDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AnalyticsDbContext>()
            .UseSqlServer("Server=localhost;Database=Analytics;Trusted_Connection=True;TrustServerCertificate=True")
            .Options);
}

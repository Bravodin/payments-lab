using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Payments.Api.Features.Payments.Persistence;

// Usada só pelas ferramentas do EF (dotnet ef migrations add / bundle).
// Sem ela, o EF sobe a API inteira para achar o DbContext, e no CI não há
// connection string. A connection string real é passada na hora de aplicar:
//   efbundle --connection "<connection string>"
internal sealed class PaymentsDbContextFactory : IDesignTimeDbContextFactory<PaymentsDbContext>
{
    // Só para gerar código; nunca é usada para conectar.
    private const string PlaceholderConnectionString = "Server=localhost;Database=Payments;TrustServerCertificate=True";

    public PaymentsDbContext CreateDbContext(string[] args)
    {
        // Mesmas fontes da API: user-secrets (local) e variáveis de ambiente.
        var configuration = new ConfigurationBuilder()
            .AddUserSecrets(typeof(PaymentsDbContextFactory).Assembly, optional: true)
            .AddEnvironmentVariables()
            .Build();

        var connectionString = configuration.GetConnectionString("Payments") ?? PlaceholderConnectionString;

        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseSqlServer(connectionString)
            .Options;

        return new PaymentsDbContext(options);
    }
}

using DotNet.Testcontainers.Builders;
using Testcontainers.ServiceBus;

namespace Payments.Tests.ServiceBus;

// Emulador do Service Bus, uma vez para a coleção, com as mesmas filas do docker compose.
public sealed class ServiceBusFixture : IAsyncLifetime
{
    private static readonly string EmulatorConfig =
        Path.Combine(AppContext.BaseDirectory, "servicebus-emulator", "Config.json");

    private readonly ServiceBusContainer _container =
        new ServiceBusBuilder("mcr.microsoft.com/azure-messaging/servicebus-emulator:latest")
            .WithAcceptLicenseAgreement(true)
            .WithResourceMapping(FilePath.Of(EmulatorConfig), DirectoryPath.Of("/ServiceBus_Emulator/ConfigFiles/"))
            .Build();

    public string ConnectionString => _container.GetConnectionString();

    public Task InitializeAsync() => _container.StartAsync();

    public async Task DisposeAsync() => await _container.DisposeAsync();
}

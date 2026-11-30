using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Payments.Api.Messaging;

namespace Payments.Api.Features.Payments.Persistence;

public sealed class PaymentsDbContext(DbContextOptions<PaymentsDbContext> options) : DbContext(options)
{
    public DbSet<Payment> Payments => Set<Payment>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Payment>(Configure);
        modelBuilder.Entity<OutboxMessage>(ConfigureOutbox);
    }

    private static void ConfigureOutbox(EntityTypeBuilder<OutboxMessage> message)
    {
        message.ToTable("OutboxMessages");
        message.HasKey(m => m.Id);
        message.Property(m => m.Id).ValueGeneratedNever();
        message.Property(m => m.Type).HasMaxLength(100).IsUnicode(false).IsRequired();
        message.Property(m => m.Destination).HasMaxLength(100).IsUnicode(false).IsRequired();
        message.Property(m => m.Payload).IsRequired();
        message.Property(m => m.LastError).HasMaxLength(1000);

        // Busca do publicador: pendentes, mais antigas primeiro. Índice só das pendentes.
        message.HasIndex(m => m.CreatedAt)
            .HasDatabaseName("IX_OutboxMessages_Pending")
            .HasFilter("[ProcessedAt] IS NULL");
    }

    private static void Configure(EntityTypeBuilder<Payment> payment)
    {
        payment.ToTable("Payments");
        payment.HasKey(p => p.Id);

        // O Id é gerado pela aplicação (Guid.NewGuid), não pelo banco.
        payment.Property(p => p.Id).ValueGeneratedNever();

        payment.Property(p => p.IdempotencyKey).HasMaxLength(100).IsRequired();
        payment.Property(p => p.Amount).HasPrecision(18, 2);
        payment.Property(p => p.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false).IsRequired();

        // Status como texto: legível em consultas e não quebra se a ordem do enum mudar.
        payment.Property(p => p.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false);

        // Garante a idempotência entre pods: o banco aceita só um INSERT por chave.
        payment.HasIndex(p => p.IdempotencyKey).IsUnique();

        // Consulta da reconciliação: WHERE Status IN (...) AND UpdatedAt < @limite.
        payment.HasIndex(p => new { p.Status, p.UpdatedAt });

        // Concorrência otimista: o UPDATE só acontece se a linha não mudou desde a leitura.
        // Propriedade de sombra: existe no banco, mas o domínio (Payment) não precisa conhecê-la.
        payment.Property<byte[]>("RowVersion").IsRowVersion();
    }
}

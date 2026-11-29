using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Payments.Api.Features.Payments.Persistence;

public sealed class PaymentsDbContext(DbContextOptions<PaymentsDbContext> options) : DbContext(options)
{
    public DbSet<Payment> Payments => Set<Payment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Payment>(Configure);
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

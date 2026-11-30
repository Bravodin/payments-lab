using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sales.Api.Features.Orders.Outbox;

namespace Sales.Api.Features.Orders.Persistence;

// Banco próprio da Sales: nada é compartilhado com o banco da Payments.
public sealed class SalesDbContext(DbContextOptions<SalesDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>(Configure);
        modelBuilder.Entity<OutboxMessage>(ConfigureOutbox);
    }

    private static void Configure(EntityTypeBuilder<Order> order)
    {
        order.ToTable("Orders");
        order.HasKey(o => o.Id);
        order.Property(o => o.Id).ValueGeneratedNever();

        order.Property(o => o.IdempotencyKey).HasMaxLength(100).IsRequired();
        order.Property(o => o.Total).HasPrecision(18, 2);
        order.Property(o => o.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false).IsRequired();
        order.Property(o => o.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false);

        // Idempotência entre pods: o banco aceita só um INSERT por chave.
        order.HasIndex(o => o.IdempotencyKey).IsUnique();
        order.HasIndex(o => o.CustomerId);

        // Concorrência otimista (ex.: resultado do pagamento x cancelamento).
        order.Property<byte[]>("RowVersion").IsRowVersion();

        // Itens: tabela OrderItems, pertencem ao pedido (sem existência própria).
        order.OwnsMany(o => o.Items, item =>
        {
            item.ToTable("OrderItems");
            item.WithOwner().HasForeignKey("OrderId");
            item.Property<int>("Id").ValueGeneratedOnAdd();
            item.HasKey("Id");
            item.Property(i => i.Sku).HasMaxLength(50).IsRequired();
            item.Property(i => i.UnitPrice).HasPrecision(18, 2);
            item.Ignore(i => i.LineTotal);
        });
        order.Navigation(o => o.Items).HasField("_items").UsePropertyAccessMode(PropertyAccessMode.Field);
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
}

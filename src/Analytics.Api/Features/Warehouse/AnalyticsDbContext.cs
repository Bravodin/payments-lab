using Microsoft.EntityFrameworkCore;

namespace Analytics.Api.Features.Warehouse;

// O EF Core só define e migra o schema do warehouse. A carga (MERGE) e as consultas
// do dashboard são SQL escrito à mão (SqlClient): é onde o SQL Server faz o trabalho pesado.
public sealed class AnalyticsDbContext(DbContextOptions<AnalyticsDbContext> options) : DbContext(options)
{
    public DbSet<DimDate> Dates => Set<DimDate>();

    public DbSet<FactOrder> Orders => Set<FactOrder>();

    public DbSet<FactOrderLine> OrderLines => Set<FactOrderLine>();

    public DbSet<FactPayment> Payments => Set<FactPayment>();

    public DbSet<Watermark> Watermarks => Set<Watermark>();

    public DbSet<EtlRun> Runs => Set<EtlRun>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<DimDate>(date =>
        {
            date.ToTable("DimDate", "dw");
            date.HasKey(d => d.DateKey);
            date.Property(d => d.DateKey).ValueGeneratedNever();
            date.HasIndex(d => d.Date).IsUnique();
        });

        modelBuilder.Entity<FactOrder>(order =>
        {
            order.ToTable("FactOrder", "dw");
            order.HasKey(o => o.OrderId);
            order.Property(o => o.OrderId).ValueGeneratedNever();
            order.Property(o => o.Status).HasMaxLength(20).IsUnicode(false);
            order.Property(o => o.Total).HasPrecision(18, 2);
            order.Property(o => o.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false);
            // As consultas do dashboard filtram por período de criação.
            order.HasIndex(o => o.CreatedAt).IncludeProperties(o => new { o.Status, o.Total, o.CustomerId, o.PaidAt, o.IsSynthetic });
            order.HasIndex(o => o.CreatedDateKey);
            order.HasOne<DimDate>().WithMany().HasForeignKey(o => o.CreatedDateKey).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<FactOrderLine>(line =>
        {
            line.ToTable("FactOrderLine", "dw");
            line.HasKey(l => new { l.OrderId, l.LineNumber });
            line.Property(l => l.Sku).HasMaxLength(50);
            line.Property(l => l.UnitPrice).HasPrecision(18, 2);
            line.Property(l => l.LineTotal).HasPrecision(18, 2);
            line.HasOne<FactOrder>().WithMany().HasForeignKey(l => l.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FactPayment>(payment =>
        {
            payment.ToTable("FactPayment", "dw");
            payment.HasKey(p => p.PaymentId);
            payment.Property(p => p.PaymentId).ValueGeneratedNever();
            payment.Property(p => p.Status).HasMaxLength(20).IsUnicode(false);
            payment.Property(p => p.Amount).HasPrecision(18, 2);
            payment.Property(p => p.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false);
            payment.HasIndex(p => p.CreatedAt).IncludeProperties(p => new { p.Status, p.Amount, p.WasUnknown, p.IsSynthetic });
            payment.HasIndex(p => p.OrderId);
            payment.HasOne<DimDate>().WithMany().HasForeignKey(p => p.CreatedDateKey).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<Watermark>(watermark =>
        {
            watermark.ToTable("Watermark", "etl");
            watermark.HasKey(w => w.Source);
            watermark.Property(w => w.Source).HasMaxLength(50).IsUnicode(false);
        });

        modelBuilder.Entity<EtlRun>(run =>
        {
            run.ToTable("Run", "etl");
            run.HasKey(r => r.Id);
            run.Property(r => r.Source).HasMaxLength(50).IsUnicode(false);
            run.Property(r => r.Status).HasMaxLength(20).IsUnicode(false);
            run.Property(r => r.Error).HasMaxLength(2000);
            run.HasIndex(r => new { r.Source, r.StartedAt });
        });
    }
}

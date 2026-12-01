namespace Analytics.Api.Features.Warehouse;

// Star schema do banco Analytics (ADR 0017).
//   dw.DimDate       dimensão de data (dia de negócio, horário de Brasília)
//   dw.FactOrder     um registro por pedido (grão: pedido), estado atual
//   dw.FactOrderLine um registro por item do pedido (grão: linha)
//   dw.FactPayment   um registro por pagamento (grão: pagamento), estado atual
//   etl.Watermark    até onde cada fonte já foi carregada (rowversion)
//   etl.Run          histórico das cargas: frescor e conferência de contagem
// IsSynthetic marca o histórico gerado para demonstração: nunca se mistura com o real
// sem o leitor saber (o dashboard mostra e permite filtrar).

public sealed class DimDate
{
    // AAAAMMDD: chave inteira legível, padrão de data warehouse.
    public int DateKey { get; set; }

    public DateOnly Date { get; set; }

    public short Year { get; set; }

    public byte Quarter { get; set; }

    public byte Month { get; set; }

    public byte Day { get; set; }

    // 1 = domingo ... 7 = sábado (mesma convenção do DATEPART do SQL Server).
    public byte DayOfWeek { get; set; }

    public bool IsWeekend { get; set; }

    public static int KeyOf(DateOnly date) => (date.Year * 10000) + (date.Month * 100) + date.Day;
}

public sealed class FactOrder
{
    public Guid OrderId { get; set; }

    public Guid CustomerId { get; set; }

    // Dia de negócio da criação (horário de Brasília).
    public int CreatedDateKey { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    // Quando o pedido ficou Paid (primeira vez que a carga o viu pago).
    public DateTimeOffset? PaidAt { get; set; }

    public string Status { get; set; } = string.Empty;

    public decimal Total { get; set; }

    public string Currency { get; set; } = string.Empty;

    public int ItemCount { get; set; }

    public int Units { get; set; }

    public bool IsSynthetic { get; set; }

    // rowversion da origem (como bigint): diz de qual versão da linha o fato veio.
    public long SourceVersion { get; set; }

    public DateTimeOffset LoadedAt { get; set; }
}

public sealed class FactOrderLine
{
    public Guid OrderId { get; set; }

    public int LineNumber { get; set; }

    public string Sku { get; set; } = string.Empty;

    public int Quantity { get; set; }

    public decimal UnitPrice { get; set; }

    public decimal LineTotal { get; set; }

    public bool IsSynthetic { get; set; }
}

public sealed class FactPayment
{
    public Guid PaymentId { get; set; }

    public Guid OrderId { get; set; }

    public int CreatedDateKey { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    // Quando chegou a um estado final (Paid ou Failed).
    public DateTimeOffset? SettledAt { get; set; }

    public string Status { get; set; } = string.Empty;

    public decimal Amount { get; set; }

    public string Currency { get; set; } = string.Empty;

    // Passou por Unknown (timeout no provedor) em alguma carga. Nunca volta a false:
    // a origem só guarda o estado atual, o warehouse guarda que ele aconteceu.
    public bool WasUnknown { get; set; }

    public bool IsSynthetic { get; set; }

    public long SourceVersion { get; set; }

    public DateTimeOffset LoadedAt { get; set; }
}

public sealed class Watermark
{
    public string Source { get; set; } = string.Empty;

    public long LastVersion { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class EtlRun
{
    public long Id { get; set; }

    public string Source { get; set; } = string.Empty;

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public int RowsRead { get; set; }

    // Total de linhas na origem no momento da carga: conferência de contagem.
    public long? SourceRowCount { get; set; }

    public string Status { get; set; } = string.Empty;

    public string? Error { get; set; }
}

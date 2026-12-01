namespace Analytics.Api.Features.Elt;

public sealed class EltOptions
{
    public const string SectionName = "Elt";

    // Intervalo entre duas cargas. É o "frescor" máximo esperado do dashboard.
    public int IntervalSeconds { get; set; } = 60;

    // Linhas por lote: cada lote é gravado numa transação, junto com a marca d'água.
    public int BatchSize { get; set; } = 1000;

    // Dias de histórico sintético para a demonstração (0 = nenhum). Marcado com IsSynthetic.
    public int SyntheticHistoryDays { get; set; }
}

// Dia de negócio: horário de Brasília. O Brasil não tem horário de verão desde 2019,
// então o deslocamento é fixo (-03:00) e não depende do fuso instalado no container.
public static class BusinessCalendar
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(-3);

    public static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(Offset).DateTime);
}

using System.Globalization;
using System.Text.RegularExpressions;
using Azure;
using Azure.Communication.Email;

namespace Analytics.Api.Features.Dashboard;

// "Enviar por e-mail" (AB#69): a mesma planilha do dashboard, anexada, para o e-mail que a pessoa
// digitar. Azure Communication Services com a identidade da carga (sem connection string).
// O dashboard é público: o endereço é validado aqui (mesma regex do navegador), o envio tem limite
// por hora e o endereço nunca vai para o log.
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>Endpoint do Communication Services (https://acs-....communication.azure.com). Vazio = desligado.</summary>
    public string? Endpoint { get; set; }

    /// <summary>Remetente do domínio gerenciado (DoNotReply@....azurecomm.net).</summary>
    public string? Sender { get; set; }

    /// <summary>Envios por hora, por réplica da API.</summary>
    public int MaxPerHour { get; set; } = 20;
}

public sealed record EmailRequest(string? Email);

public interface IDashboardMailer
{
    bool Enabled { get; }

    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

public sealed class AcsDashboardMailer(EmailClient? client, EmailOptions options) : IDashboardMailer
{
    public bool Enabled => client != null && !string.IsNullOrWhiteSpace(options.Sender);

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        if (client is null)
        {
            throw new InvalidOperationException("Email:Endpoint não configurado.");
        }
        // Started: o Communication Services aceitou; a entrega segue assíncrona do lado dele.
        await client.SendAsync(WaitUntil.Started, message, cancellationToken);
    }
}

public static partial class DashboardEmail
{
    // Mesma regra do navegador (storefront/dashboard.js): algo@algo.dominio, sem espaços, até 254 caracteres.
    [GeneratedRegex(@"^[^\s@]{1,64}@[^\s@]+\.[^\s@]{2,}$", RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    public static bool IsValid(string? email) =>
        !string.IsNullOrWhiteSpace(email) && email.Length <= 254 && Address().IsMatch(email);

    public static EmailMessage Build(string sender, string recipient, DashboardResponse dashboard, byte[] workbook, bool english)
    {
        ArgumentNullException.ThrowIfNull(dashboard);
        string T(string pt, string en) => english ? en : pt;
        var days = dashboard.Period.Days;
        var to = dashboard.Period.To.ToOffset(Elt.BusinessCalendar.Offset);
        var date = to.ToString(english ? "MM/dd/yyyy HH:mm" : "dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        var synthetic = dashboard.IncludeSynthetic
            ? T("inclui o histórico sintético da demonstração", "includes the demo's synthetic history")
            : T("só pedidos reais", "real orders only");

        var subject = T($"Dashboard executivo · Payments Lab · últimos {days} dias",
            $"Executive dashboard · Payments Lab · last {days} days");
        var text = T(
            $"Segue em anexo o dashboard executivo do Payments Lab: últimos {days} dias, gerado em {date} (horário de Brasília), {synthetic}.\n\nA planilha tem o resumo dos indicadores, as vendas por dia, o funil, os produtos, a aba Dados (um item de pedido por linha) e tabelas dinâmicas prontas.\n\nVocê recebeu este e-mail porque alguém pediu o envio no dashboard. Não responda: esta caixa não é lida.",
            $"Attached is the Payments Lab executive dashboard: last {days} days, generated on {date} (Brasília time), {synthetic}.\n\nThe workbook has the indicator summary, daily sales, the funnel, products, the Data sheet (one order item per row) and ready-made pivot tables.\n\nYou received this email because someone requested it on the dashboard. Do not reply: this mailbox is not monitored.");

        var message = new EmailMessage(sender, recipient, new EmailContent(subject) { PlainText = text });
        message.Attachments.Add(new EmailAttachment(DashboardWorkbook.FileName(dashboard), DashboardWorkbook.ContentType, BinaryData.FromBytes(workbook)));
        return message;
    }
}

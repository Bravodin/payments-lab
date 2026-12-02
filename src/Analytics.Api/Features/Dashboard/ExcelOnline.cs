using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.Options;

namespace Analytics.Api.Features.Dashboard;

// "Abrir no Excel Online" (AB#68): grava o mesmo .xlsx do botão Exportar num site do SharePoint e
// devolve um link para abrir no Excel para a web, sem nada instalado.
// - Identidade da carga (workload identity), permissão Sites.ReadWrite.All na demonstração (o certo seria
//   Sites.Selected, só neste site; ver docs/analytics/metricas.md). Nenhuma senha ou chave.
// - Um arquivo por visão (período, sintéticos, idioma), sobrescrito: clicar de novo não acumula arquivos.
// - Link de edição para qualquer pessoa com o link (demonstração), válido por poucas horas.
public sealed class ExcelOnlineOptions
{
    public const string SectionName = "ExcelOnline";

    /// <summary>Site do SharePoint no formato do Graph: "contoso.sharepoint.com:/sites/PaymentsLab". Vazio = desligado.</summary>
    public string? Site { get; set; }

    public string Folder { get; set; } = "Relatorios";

    public int LinkHours { get; set; } = 24;
}

public sealed record ExcelOnlineLink(string Url, DateTimeOffset ExpiresAt, string FileName);

public sealed class ExcelOnlineException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class ExcelOnlinePublisher(HttpClient http, TokenCredential credential, IOptions<ExcelOnlineOptions> options, TimeProvider clock)
{
    private const string Graph = "https://graph.microsoft.com/v1.0";

    public bool Enabled => !string.IsNullOrWhiteSpace(options.Value.Site);

    /// <summary>Nome fixo por visão: o arquivo é sobrescrito a cada clique.</summary>
    public static string FileName(int days, bool synthetic, bool english) =>
        $"dashboard-{days}d-{(synthetic ? "com" : "sem")}-sintetico-{(english ? "en" : "pt")}.xlsx";

    public async Task<ExcelOnlineLink> PublishAsync(string fileName, byte[] content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!Enabled)
        {
            throw new InvalidOperationException("ExcelOnline:Site não configurado.");
        }

        var settings = options.Value;
        var token = await credential.GetTokenAsync(new TokenRequestContext(["https://graph.microsoft.com/.default"]), cancellationToken);

        // 1. Id do site a partir do endereço (contoso.sharepoint.com:/sites/Nome).
        var site = await SendAsync(HttpMethod.Get, $"{Graph}/sites/{settings.Site}", token.Token, null, cancellationToken);
        var siteId = site.GetProperty("id").GetString();

        // 2. Upload simples (até 250 MB; a planilha tem poucas centenas de KB). PUT sobrescreve.
        var path = Uri.EscapeDataString($"{settings.Folder}/{fileName}").Replace("%2F", "/", StringComparison.Ordinal);
        using var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue(DashboardWorkbook.ContentType);
        var item = await SendAsync(HttpMethod.Put, $"{Graph}/sites/{siteId}/drive/root:/{path}:/content", token.Token, body, cancellationToken);
        var itemId = item.GetProperty("id").GetString();

        // 3. Link de edição anônimo com validade (o Excel para a web monta as tabelas dinâmicas).
        var expiresAt = clock.GetUtcNow().AddHours(settings.LinkHours);
        using var linkRequest = JsonContent.Create(new
        {
            type = "edit",
            scope = "anonymous",
            expirationDateTime = expiresAt.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
        });
        var link = await SendAsync(HttpMethod.Post, $"{Graph}/sites/{siteId}/drive/items/{itemId}/createLink", token.Token, linkRequest, cancellationToken);
        var url = link.GetProperty("link").GetProperty("webUrl").GetString()
            ?? throw new ExcelOnlineException("O SharePoint não devolveu o link.");

        return new ExcelOnlineLink(url, expiresAt, fileName);
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string url, string token, HttpContent? content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // Só o status e o código do Graph: o corpo pode ter detalhes do tenant.
            var code = TryGetErrorCode(text);
            throw new ExcelOnlineException($"Graph {method} {(int)response.StatusCode} {code}");
        }
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string TryGetErrorCode(string text)
    {
        try
        {
            return JsonDocument.Parse(text).RootElement.GetProperty("error").GetProperty("code").GetString() ?? "";
        }
        catch (JsonException)
        {
            return "";
        }
        catch (KeyNotFoundException)
        {
            return "";
        }
        catch (InvalidOperationException)
        {
            return "";
        }
    }
}

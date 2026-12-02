using System.Net;
using System.Text;
using System.Text.Json;
using Analytics.Api.Features.Dashboard;
using Azure.Core;
using Microsoft.Extensions.Options;

namespace Analytics.Tests;

// Publicação no SharePoint (AB#68) contra um Graph falso: ordem das chamadas, o que vai em cada uma
// e o que volta para o navegador. Nada sai da máquina.
public sealed class ExcelOnlineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void WithoutASiteItIsOff()
    {
        var publisher = Publisher(new FakeGraph(), site: null);

        Assert.False(publisher.Enabled);
    }

    [Fact]
    public void OneFilePerView()
    {
        Assert.Equal("dashboard-30d-com-sintetico-pt.xlsx", ExcelOnlinePublisher.FileName(30, synthetic: true, english: false));
        Assert.Equal("dashboard-7d-sem-sintetico-en.xlsx", ExcelOnlinePublisher.FileName(7, synthetic: false, english: true));
    }

    [Fact]
    public async Task UploadsTheWorkbookAndReturnsAnAnonymousEditLinkThatExpires()
    {
        var graph = new FakeGraph();
        var publisher = Publisher(graph, "contoso.sharepoint.com:/sites/PaymentsLab");
        var content = new byte[] { 1, 2, 3 };

        var link = await publisher.PublishAsync("dashboard-30d-com-sintetico-pt.xlsx", content, CancellationToken.None);

        Assert.Equal("https://contoso.sharepoint.com/:x:/s/PaymentsLab/abc", link.Url);
        Assert.Equal(Now.AddHours(24), link.ExpiresAt);

        Assert.Collection(graph.Requests,
            site =>
            {
                Assert.Equal(HttpMethod.Get, site.Method);
                Assert.Equal("https://graph.microsoft.com/v1.0/sites/contoso.sharepoint.com:/sites/PaymentsLab", site.Url);
            },
            upload =>
            {
                Assert.Equal(HttpMethod.Put, upload.Method);
                Assert.Equal("https://graph.microsoft.com/v1.0/sites/site-1/drive/root:/Relatorios/dashboard-30d-com-sintetico-pt.xlsx:/content", upload.Url);
                Assert.Equal(content, upload.Body);
                Assert.Equal(DashboardWorkbook.ContentType, upload.ContentType);
            },
            share =>
            {
                Assert.Equal(HttpMethod.Post, share.Method);
                Assert.Equal("https://graph.microsoft.com/v1.0/sites/site-1/drive/items/item-1/createLink", share.Url);
                using var json = JsonDocument.Parse(share.Body);
                Assert.Equal("edit", json.RootElement.GetProperty("type").GetString());
                Assert.Equal("anonymous", json.RootElement.GetProperty("scope").GetString());
                Assert.Equal("2026-12-03T15:00:00Z", json.RootElement.GetProperty("expirationDateTime").GetString());
            });
        Assert.All(graph.Requests, r => Assert.Equal("Bearer token-graph", r.Authorization));
    }

    [Fact]
    public async Task AGraphErrorBecomesAnExceptionWithoutTheResponseBody()
    {
        var graph = new FakeGraph { FailUpload = true };
        var publisher = Publisher(graph, "contoso.sharepoint.com:/sites/PaymentsLab");

        var error = await Assert.ThrowsAsync<ExcelOnlineException>(() =>
            publisher.PublishAsync("x.xlsx", [1], CancellationToken.None));

        Assert.Contains("403", error.Message, StringComparison.Ordinal);
        Assert.Contains("accessDenied", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("segredo", error.Message, StringComparison.Ordinal);
        Assert.Equal(2, graph.Requests.Count);
    }

    private static ExcelOnlinePublisher Publisher(FakeGraph graph, string? site) =>
        new(new HttpClient(graph), new FakeCredential(),
            Options.Create(new ExcelOnlineOptions { Site = site }), new TestClock(Now));

    private sealed record Sent(HttpMethod Method, string Url, byte[] Body, string? ContentType, string? Authorization);

    private sealed class FakeGraph : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        public bool FailUpload { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            Requests.Add(new Sent(request.Method, request.RequestUri!.OriginalString, body,
                request.Content?.Headers.ContentType?.MediaType, request.Headers.Authorization?.ToString()));

            return (request.Method.Method, FailUpload) switch
            {
                ("GET", _) => Json(HttpStatusCode.OK, """{"id":"site-1"}"""),
                ("PUT", true) => Json(HttpStatusCode.Forbidden, """{"error":{"code":"accessDenied","message":"segredo do tenant"}}"""),
                ("PUT", false) => Json(HttpStatusCode.Created, """{"id":"item-1"}"""),
                _ => Json(HttpStatusCode.Created, """{"link":{"webUrl":"https://contoso.sharepoint.com/:x:/s/PaymentsLab/abc"}}"""),
            };
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("token-graph", DateTimeOffset.MaxValue);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }
}

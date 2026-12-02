using Analytics.Api.Features.Dashboard;

namespace Analytics.Tests;

// Envio por e-mail (AB#69): validação do endereço (mesma regra do navegador) e a mensagem montada.
public sealed class DashboardEmailTests
{
    [Theory]
    [InlineData("gestor@empresa.com.br")]
    [InlineData("a.b+relatorio@sub.dominio.io")]
    public void AcceptsAddresses(string email) => Assert.True(DashboardEmail.IsValid(email));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sem-arroba")]
    [InlineData("a@b")]
    [InlineData("a @b.com")]
    [InlineData("a@b.c")]
    [InlineData("a@@b.com")]
    public void RejectsAddresses(string? email) => Assert.False(DashboardEmail.IsValid(email));

    [Fact]
    public void RejectsVeryLongAddresses() =>
        Assert.False(DashboardEmail.IsValid(new string('a', 60) + "@" + new string('b', 200) + ".com"));

    [Fact]
    public void TheMessageCarriesTheWorkbookAndThePeriod()
    {
        var dashboard = DashboardWorkbookTests.Sample();
        var workbook = new byte[] { 1, 2, 3 };

        var message = DashboardEmail.Build("DoNotReply@x.azurecomm.net", "gestor@empresa.com", dashboard, workbook, english: false);

        Assert.Equal("DoNotReply@x.azurecomm.net", message.SenderAddress);
        Assert.Equal("gestor@empresa.com", Assert.Single(message.Recipients.To).Address);
        Assert.Contains("últimos 30 dias", message.Content.Subject, StringComparison.Ordinal);
        Assert.Contains("Não responda", message.Content.PlainText, StringComparison.Ordinal);
        var attachment = Assert.Single(message.Attachments);
        Assert.Equal(DashboardWorkbook.FileName(dashboard), attachment.Name);
        Assert.Equal(DashboardWorkbook.ContentType, attachment.ContentType);
        Assert.Equal(workbook, attachment.Content.ToArray());
    }

    [Fact]
    public void SpeaksEnglishWhenAsked()
    {
        var message = DashboardEmail.Build("s@x.azurecomm.net", "m@e.com", DashboardWorkbookTests.Sample(), [1], english: true);

        Assert.Contains("last 30 days", message.Content.Subject, StringComparison.Ordinal);
        Assert.Contains("Do not reply", message.Content.PlainText, StringComparison.Ordinal);
    }
}

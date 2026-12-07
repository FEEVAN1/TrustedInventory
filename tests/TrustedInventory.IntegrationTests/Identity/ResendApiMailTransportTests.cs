using System.Net;
using System.Text.Json.Nodes;
using TrustedInventory.Api.Identity;

namespace TrustedInventory.IntegrationTests.Identity;

/// <summary>
/// DEC-124: identity email through Resend's HTTPS API where the host blocks SMTP. No network: a stub stands in for Resend and records
/// what would have been sent.
/// </summary>
public sealed class ResendApiMailTransportTests
{
    private static readonly IdentityMailOptions Options = new()
    {
        Transport = "resend-api", ApiKey = "re_synthetic_key", FromAddress = "no-reply@example.test", FromName = "TrustedInventory",
        ReplyTo = "hello@example.test",
    };

    [Fact]
    [Trait("Requirement", "IDN-002")]
    public async Task A_message_is_posted_once_with_the_key_as_a_bearer_token_and_both_bodies()
    {
        var stub = new Stub(HttpStatusCode.OK);
        var transport = new ResendApiMailTransport(new HttpClient(stub) { BaseAddress = new Uri("https://resend.example.test/") }, Options);
        await transport.SendAsync("person@example.test", new IdentityMailContent("Confirm your email", "Plain text", "<p>Html</p>"), CancellationToken.None);

        var request = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://resend.example.test/emails", request.Uri);
        Assert.Equal("Bearer re_synthetic_key", request.Authorization);
        var body = JsonNode.Parse(request.Body)!;
        Assert.Equal("\"TrustedInventory\" <no-reply@example.test>", (string?)body["from"]);
        Assert.Equal("person@example.test", (string?)body["to"]![0]);
        Assert.Equal(["Confirm your email", "Plain text", "<p>Html</p>", "hello@example.test"],
            new[] { (string)body["subject"]!, (string)body["text"]!, (string)body["html"]!, (string)body["reply_to"]! });
    }

    [Fact]
    [Trait("Requirement", "IDN-002")]
    public async Task A_refused_message_throws_so_the_outbox_retries_it_without_logging_the_response()
    {
        var stub = new Stub(HttpStatusCode.UnprocessableEntity, """{"message":"secret detail"}""");
        var transport = new ResendApiMailTransport(new HttpClient(stub) { BaseAddress = new Uri("https://resend.example.test/") }, Options);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            transport.SendAsync("person@example.test", new IdentityMailContent("s", "t", "h"), CancellationToken.None));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, ex.StatusCode);
        Assert.DoesNotContain("secret detail", IdentityMailer.Describe(ex), StringComparison.Ordinal);
    }

    private sealed record Seen(HttpMethod Method, string Uri, string? Authorization, string Body);

    private sealed class Stub(HttpStatusCode status, string response = """{"id":"synthetic"}""") : HttpMessageHandler
    {
        public List<Seen> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new Seen(request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(),
                await request.Content!.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(status) { Content = new StringContent(response) };
        }
    }
}

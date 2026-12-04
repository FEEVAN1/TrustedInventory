using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using TrustedInventory.Application.Billing;
using TrustedInventory.Infrastructure.Billing;

namespace TrustedInventory.Api.Endpoints;

/// <summary>
/// [SIMULATED BILLING] The simulator's hosted checkout and portal pages (DEC-121), served by the API only when
/// it is not Production and the simulator is the provider. They stand in for a provider's payment page: the person chooses an outcome
/// and the page drives the simulator's test console, whose signed event goes through the ordinary webhook verification and inbox, so
/// the subscription changes only when the worker processes the verified event (SUI-001). Nothing is charged; no card is asked for.
/// The checkout reference in the address is the only key, as with a real provider's hosted page. Not part of the API contract.
/// </summary>
public static class BillingSimulatorPages
{
    public const string Prefix = "/simulator/billing";

    private const string Css =
        "body{font-family:system-ui,sans-serif;margin:0;background:#f4f6f9;color:#1b2430}" +
        "main{max-width:30rem;margin:2rem auto;padding:1.5rem;background:#fff;border:1px solid #c9d3df;border-radius:8px}" +
        ".sim{background:#fff3c4;border:1px solid #c9a227;padding:.5rem .75rem;border-radius:6px;font-weight:600}" +
        "dl{display:grid;grid-template-columns:auto 1fr;gap:.4rem 1rem}dt{color:#4a5868}dd{margin:0;font-weight:600}" +
        "form{display:inline}button,a.button{font:inherit;padding:.6rem 1rem;border-radius:6px;border:1px solid #1d4f91;margin:.25rem .5rem .25rem 0;" +
        "cursor:pointer;text-decoration:none;display:inline-block}.pay{background:#1d4f91;color:#fff}.decline{background:#fff;color:#8a1c1c;border-color:#8a1c1c}" +
        "a.button{background:#fff;color:#1d4f91}.problem{color:#8a1c1c;font-weight:600}";

    private static readonly string CssHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Css)));

    public static void MapBillingSimulatorPages(this WebApplication app)
    {
        if (app.Environment.IsProduction() || app.Services.GetService<SimulatedBillingProvider>() is null)
            return;
        var returnUrl = app.Services.GetRequiredService<BillingOptions>().ReturnUrl;
        var returnOrigin = new Uri(returnUrl).GetLeftPart(UriPartial.Authority);
        var pages = app.MapGroup(Prefix).AllowAnonymous();

        pages.MapGet("/checkout/{reference}", (HttpContext http, SimulatedBillingProvider sim, TimeProvider clock, string reference, string? declined) =>
        {
            var found = sim.HostedCheckout(reference);
            if (found is not { } c)
                return Page(http, returnOrigin, 404, "Checkout not found",
                    "<p class=\"problem\">This simulated checkout is not known. The simulator keeps checkouts in memory, so they are lost when the API " +
                    $"restarts.</p><p><a class=\"button\" href=\"{Enc(returnUrl)}\">Back to TrustedInventory</a> and start the payment again.</p>");
            var amount = Money(c.Price);
            var interval = c.Price.Interval.ToString().ToLowerInvariant();
            var terms = $"<dl><dt>Amount</dt><dd>{Enc(amount)}</dd><dt>Billed</dt><dd>every {Enc(interval)}</dd>" +
                        $"<dt>Reference</dt><dd>{Enc(reference)}</dd></dl>";
            if (c.Paid)
                return Page(http, returnOrigin, 200, "Already paid",
                    $"{terms}<p>This checkout was already paid.</p><p><a class=\"button\" href=\"{Enc(returnUrl)}\">Back to TrustedInventory</a></p>");
            if (c.Checkout.ExpiresAt <= clock.GetUtcNow())
                return Page(http, returnOrigin, 410, "Checkout expired",
                    $"{terms}<p class=\"problem\">This checkout expired.</p><p><a class=\"button\" href=\"{Enc(returnUrl)}\">Back to TrustedInventory</a></p>");
            var action = $"{Prefix}/checkout/{Uri.EscapeDataString(reference)}";
            return Page(http, returnOrigin, 200, "Pay for your subscription",
                terms +
                (declined is not null ? "<p class=\"problem\" role=\"alert\">The card was declined (simulated). Nothing was charged; try again.</p>" : "") +
                "<p>Choose what the payment provider should report. No card details are needed and nothing is charged.</p>" +
                $"<form method=\"post\" action=\"{Enc(action)}/pay\"><button class=\"pay\" type=\"submit\">Pay {Enc(amount)} (simulated)</button></form>" +
                $"<form method=\"post\" action=\"{Enc(action)}/decline\"><button class=\"decline\" type=\"submit\">Decline the card (simulated)</button></form>" +
                $"<p><a class=\"button\" href=\"{Enc(returnUrl)}\">Cancel and go back</a></p>");
        });

        pages.MapPost("/checkout/{reference}/pay", async (SimulatedBillingProvider sim, WebhookService webhooks, TimeProvider clock, string reference,
            CancellationToken ct) =>
        {
            if (sim.HostedCheckout(reference) is not { } c)
                return Results.Redirect($"{Prefix}/checkout/{Uri.EscapeDataString(reference)}", false, false);
            if (!c.Paid && c.Checkout.ExpiresAt > clock.GetUtcNow())
                await DeliverAsync(webhooks, sim.PayCheckout(c.Checkout.CheckoutSessionId), ct);
            return Results.Redirect(returnUrl, false, false);
        });

        pages.MapPost("/checkout/{reference}/decline", async (SimulatedBillingProvider sim, WebhookService webhooks, TimeProvider clock, string reference,
            CancellationToken ct) =>
        {
            var page = $"{Prefix}/checkout/{Uri.EscapeDataString(reference)}";
            if (sim.HostedCheckout(reference) is not { } c || c.Paid || c.Checkout.ExpiresAt <= clock.GetUtcNow())
                return Results.Redirect(page, false, false);
            await DeliverAsync(webhooks, sim.FailCheckout(c.Checkout.CheckoutSessionId), ct);
            return Results.Redirect(page + "?declined=1", false, false);
        });

        pages.MapGet("/portal/{reference}", (HttpContext http, string reference) =>
            Page(http, returnOrigin, 200, "Billing portal",
                "<p>The simulated provider keeps no cards or invoices to manage here. Plan changes and cancellation are on the Billing screen.</p>" +
                $"<p><a class=\"button\" href=\"{Enc(returnUrl)}\">Back to TrustedInventory</a></p>"));
    }

    /// <summary>The signed event takes the same path as one posted by the provider: signature verified, stored, processed by the worker.</summary>
    private static Task<WebhookAck> DeliverAsync(WebhookService webhooks, SimEvent e, CancellationToken ct) =>
        webhooks.ReceiveAsync(BillingOptions.Simulator, e.Body,
            name => string.Equals(name, SimulatedBillingProvider.SignatureHeader, StringComparison.OrdinalIgnoreCase) ? e.Signature : null, null, ct);

    private static string Money(SimPrice price)
    {
        var value = price.Amount / (decimal)Math.Pow(10, price.Exponent);
        return $"{price.Currency} {value.ToString("N" + price.Exponent.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)}";
    }

    private static string Enc(string value) => WebUtility.HtmlEncode(value);

    private static IResult Page(HttpContext http, string returnOrigin, int status, string title, string body)
    {
        // Replaces the API's JSON-only policy for this page: its one stylesheet, forms posting here and the redirect back to the web app.
        http.Response.Headers.ContentSecurityPolicy =
            $"default-src 'none'; style-src 'sha256-{CssHash}'; form-action 'self' {returnOrigin}; frame-ancestors 'none'; base-uri 'none'";
        var html = "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
                   $"<title>{Enc(title)} - Simulated billing</title><style>{Css}</style></head><body><main>" +
                   "<p class=\"sim\">[SIMULATED BILLING] Test payment page for development. Nothing is charged.</p>" +
                   $"<h1>{Enc(title)}</h1>{body}</main></body></html>";
        return Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8, status);
    }
}

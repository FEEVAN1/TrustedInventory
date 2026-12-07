using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Http.Json;
using TrustedInventory.Api.Endpoints;
using TrustedInventory.Api.Http;
using TrustedInventory.Api.Identity;
using TrustedInventory.Api.Security;
using TrustedInventory.Application;
using TrustedInventory.Application.Common;
using TrustedInventory.Application.Errors;
using TrustedInventory.Application.Security;
using TrustedInventory.Infrastructure;
using TrustedInventory.Infrastructure.Organization;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// Structured JSON logs with scopes (traceId, route, tenantId); never headers, bodies, query strings or tokens (NFR-MONITOR, DEC-079).
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o =>
{
    o.IncludeScopes = true;
    o.UseUtcTimestamp = true;
    o.TimestampFormat = "O";
});

builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 1024 * 1024); // section 06 request size
builder.Services.Configure<JsonOptions>(o => JsonDefaults.Configure(o.SerializerOptions));
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
builder.Services.AddProblemDetails();

builder.Services.AddApplication();
builder.Services.AddInfrastructure(config);
builder.Services.AddApiAuthentication(config);
builder.Services.AddInHouseIdentity(config, builder.Environment); // DEC-114: accounts, second factors and the OIDC issuer
builder.Services.AddScoped<HttpCallerAccessor>();
builder.Services.AddScoped<ICallerAccessor>(sp => sp.GetRequiredService<HttpCallerAccessor>());
builder.Services.AddTeamInfrastructure(config);
builder.Services.AddSingleton<TrustedInventory.Application.Administration.IReauthVerifier, JwtReauthVerifier>();

// Rate limit per authenticated principal, else per client address (section 06).
builder.Services.AddRateLimiter(o =>
{
    // Tenant-aware budgets (SOP-001, DEC-073).
    o.GlobalLimiter = TenantRateLimits.Create(config);
    o.OnRejected = (ctx, _) =>
    {
        OperationsMetrics.RateLimited();
        ctx.HttpContext.Response.Headers.RetryAfter = "60";
        return new ValueTask(Problems.WriteAsync(ctx.HttpContext, 429, ErrorCode.RateLimited, "Too many requests. Retry later."));
    };
});

var allowedOrigins = config.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
// Credentials (the ti_signin cookie, DEC-114) are allowed for the listed origins only; bearer calls are unaffected.
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(allowedOrigins)
    .WithHeaders("Authorization", "Content-Type", "If-Match", "Idempotency-Key", TenantContextMiddleware.TenantHeader, "X-Correlation-Id",
        AccountEndpoints.BrowserHeader)
    .AllowCredentials()
    .WithExposedHeaders("ETag", "Location", "Retry-After", "Content-Disposition")
    .WithMethods("GET", "POST", "PATCH")));

var app = builder.Build();

// Behind a hosting proxy that terminates TLS (Railway, DEC-124), the scheme and client address arrive in X-Forwarded-Proto and
// X-Forwarded-For. Off by default: trusted only where the API is reachable solely through that proxy. Only the last hop (the one the
// proxy itself appends) is used, so a client cannot choose its own address for rate limits or the webhook address allow-list.
if (config.GetValue<bool>("Proxy:TrustForwardedHeaders"))
{
    var forwarded = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        ForwardLimit = 1,
    };
    forwarded.KnownIPNetworks.Clear();
    forwarded.KnownProxies.Clear();
    app.UseForwardedHeaders(forwarded);
}
// The request log wraps the exception handler, so a refusal thrown as an exception is logged with the status the caller received (DEC-085).
app.UseMiddleware<RequestLogScope>();
app.UseExceptionHandler(e => e.Run(Problems.HandleAsync));
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}
app.Use(async (http, next) =>
{
    // The API serves JSON only: nothing may be framed, sniffed, cached or executed as a page.
    var h = http.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
    h["Referrer-Policy"] = "no-referrer";
    h.CacheControl = "no-store";
    await next();
});
app.UseContractDocs(); // Development only: Swagger UI over docs/openapi.yaml (DEC-103)
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.UseMiddleware<TenantContextMiddleware>();

// ARC-004: liveness and readiness; the only unauthenticated routes (API-001).
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });

var api = app.MapGroup("/api/v1").RequireAuthorization();
// Contract policies (x-access, x-entitlement, x-quota) attach by operationId after each endpoint is named.
((IEndpointConventionBuilder)api).Finally(OperationPolicyConvention.Apply);
api.MapIdentityEndpoints();   // GET /me: authenticated, no tenant context
api.MapAccountEndpoints();    // /account/*: sign-in steps of the in-house identity (DEC-114), before any token exists
app.MapAuthorizationEndpoints(); // /connect/*: OIDC protocol endpoints of the in-house issuer (DEC-114)
app.MapPlatformIdentityEndpoints(); // /platform/v1/users: account recovery by platform administrators (DEC-114)
api.MapSaasSignupEndpoints(); // signup, provisioning status, public plans: before any tenant exists
api.MapInvitationAcceptance(); // POST /invitations/accept: authenticated, not yet a member
api.MapBillingWebhookEndpoints(); // POST /webhooks/billing/{provider}: signature-authenticated, no token or tenant (DEC-064)
api.MapServiceStatusEndpoints(); // GET /service-status: public status and support contact (SOP-006)
api.MapTelemetryIngestion(); // POST /telemetry/readings: device credential only (TEL-001, DEC-077)
app.MapPlatformEndpoints();   // /platform/v1/*: platform operations console, no tenant context (DEC-037)
app.MapPlatformBillingEndpoints(); // /platform/v1/plan-versions: plan catalog for platform billing (DEC-062)

var tenant = api.MapGroup("").WithMetadata(TenantScopedMetadata.Instance);
tenant.MapLocationEndpoints();
tenant.MapCatalogEndpoints();
tenant.MapAdministrationEndpoints();
tenant.MapAuditEndpoints();
tenant.MapTeamEndpoints();
tenant.MapInboundEndpoints();
tenant.MapOutboundEndpoints();
tenant.MapOperationsEndpoints();
tenant.MapFileEndpoints();
tenant.MapBillingEndpoints();
tenant.MapTelemetryEndpoints();

app.Run();

public partial class Program;

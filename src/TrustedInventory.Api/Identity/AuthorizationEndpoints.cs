using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using TrustedInventory.Infrastructure.Identity;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace TrustedInventory.Api.Identity;

/// <summary>
/// The OIDC protocol endpoints of the in-house issuer (DEC-114, IDN-001). They follow the OpenID Connect standard and are described by
/// the discovery document, not by the REST contract. OpenIddict validates every request (client, redirect URI, PKCE) before these run.
/// </summary>
public static class AuthorizationEndpoints
{
    public static void MapAuthorizationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapMethods("/connect/authorize", [HttpMethods.Get, HttpMethods.Post], AuthorizeAsync).AllowAnonymous();
        app.MapPost("/connect/token", TokenAsync).AllowAnonymous();
        // Cast: a handler taking only HttpContext would otherwise bind as a raw RequestDelegate and drop the IResult.
        app.MapMethods("/connect/endsession", [HttpMethods.Get, HttpMethods.Post], (Delegate)EndSessionAsync).AllowAnonymous();
    }

    /// <summary>
    /// Issues a code for a complete sign-in. Without one, or when the client asks for a fresh one (prompt=login, or a max_age the
    /// sign-in is older than), the browser goes to the web app's sign-in page with this request as the way back. The way back leaves
    /// out prompt and max_age: the sign-in that follows is fresh by construction, and keeping them would ask again forever.
    /// </summary>
    private static async Task<IResult> AuthorizeAsync(HttpContext http, UserManager<AccountUser> users, IdentityKeys keys,
        IConfiguration config, TimeProvider clock)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("Not an OpenID Connect request.");
        var session = await SignInSession.ReadAsync(http);
        var now = clock.GetUtcNow();
        var complete = session is { Step: SignInStep.Complete };
        var fresh = complete && !request.HasPromptValue(PromptValues.Login)
            && (request.MaxAge is not { } maxAge || session!.AuthTime.AddSeconds(maxAge) >= now);

        var user = complete ? await users.FindByIdAsync(session!.UserId.ToString()) : null;
        var usable = user is not null && session!.SecurityStamp == user.SecurityStamp && !await users.IsLockedOutAsync(user);
        if (!fresh || !usable)
        {
            if (request.HasPromptValue(PromptValues.None))
                return Forbid(Errors.LoginRequired, "Sign-in is required.");
            if (complete && !usable)
                await SignInSession.EndAsync(http);
            return Results.Redirect(LoginRedirect(request, keys, config));
        }

        var identity = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, user!.Id.ToString())
            .SetClaim(Claims.Name, user.DisplayName)
            .SetClaim(Claims.PreferredUsername, user.UserName)
            .SetClaim(Claims.Email, user.Email);
        identity.AddClaim(new Claim(Claims.EmailVerified, user.EmailConfirmed ? "true" : "false", ClaimValueTypes.Boolean));
        identity.AddClaim(new Claim(Claims.AuthenticationTime,
            session!.AuthTime.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64));
        foreach (var method in session.Amr)
            identity.AddClaim(new Claim(Claims.AuthenticationMethodReference, method));
        // Everything the API and the web app read goes into both the access token and the ID token (re-authentication, DEC-009).
        identity.SetDestinations(_ => [Destinations.AccessToken, Destinations.IdentityToken]);

        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(request.GetScopes());
        principal.SetResources(IdentitySetup.ApiResource);
        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>Redeems an authorization code. The account is checked again: a lock or reset since the code was issued stops it.</summary>
    private static async Task<IResult> TokenAsync(HttpContext http, UserManager<AccountUser> users)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("Not an OpenID Connect request.");
        if (!request.IsAuthorizationCodeGrantType())
            return Forbid(Errors.UnsupportedGrantType, "Only the authorization code grant is supported.");

        var result = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = result.Principal;
        var user = principal?.GetClaim(Claims.Subject) is { } subject ? await users.FindByIdAsync(subject) : null;
        if (principal is null || user is null || await users.IsLockedOutAsync(user) || !user.EmailConfirmed || !user.TwoFactorEnabled)
            return Forbid(Errors.InvalidGrant, "The sign-in is no longer valid.");
        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static async Task<IResult> EndSessionAsync(HttpContext http)
    {
        await SignInSession.EndAsync(http);
        // OpenIddict sends the browser to the client's registered post_logout_redirect_uri when one was given.
        return Results.SignOut(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    private static string LoginRedirect(OpenIddictRequest request, IdentityKeys keys, IConfiguration config)
    {
        var parameters = request.GetParameters()
            .Where(p => p.Key is not (Parameters.Prompt or Parameters.MaxAge))
            .Select(p => new KeyValuePair<string, StringValues>(p.Key, p.Value.ToString()));
        var back = new Uri(keys.Issuer, "connect/authorize").AbsoluteUri + QueryString.Create(parameters).ToUriComponent();
        return config["Identity:LoginUrl"] + "?return=" + Uri.EscapeDataString(back);
    }

    private static IResult Forbid(string error, string description) => Results.Forbid(
        new AuthenticationProperties(new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
        }),
        [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
}

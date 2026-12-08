using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Kodex.People;

/// <summary>
/// VITRUVIUS sign-in in the browser. The service does the OpenID Connect exchange (the sign-in server takes no cross-origin calls)
/// and keeps the person in a cookie; no token reaches the page.
/// </summary>
public static class WebSignIn
{
    /// <summary>
    /// The page sends it with every request made under the cookie. A form or a link of another site cannot, so the cookie alone does nothing.
    /// </summary>
    public const string Header = "X-Kodex";

    /// <summary>The page believes it is signed in by the cookie.</summary>
    internal static bool Uses(HttpRequest request) => request.Headers.ContainsKey(Header) && string.IsNullOrEmpty(request.Headers.Authorization);

    private const string SignInPage = "/sign-in";

    /// <summary>Set when this instance is registered at the sign-in server; empty = no VITRUVIUS button.</summary>
    public static string? ClientOf(IConfiguration configuration) =>
        Identity.AuthorityOf(configuration) is not null && configuration["Kodex:Identity:ClientId"] is { Length: > 0 } client ? client : null;

    public static AuthenticationBuilder AddWebSignIn(this AuthenticationBuilder authentication, string authority, string client, IConfiguration configuration)
    {
        // The registered addresses start with it; behind a proxy the request does not know it. Unset = the request's own address.
        var publicUrl = configuration["Kodex:PublicUrl"]?.TrimEnd('/') is { Length: > 0 } url ? url : null;
        var secure = publicUrl?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        return authentication
            .AddCookie(options =>
            {
                options.Cookie.Name = "kodex.sign-in";
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = secure;
                // A working day. A password change or "sign out everywhere" at VITRUVIUS reaches Kodex when it ends.
                options.ExpireTimeSpan = TimeSpan.FromHours(12);
                options.SlidingExpiration = false;
                // An API: statuses, not redirects.
                options.Events.OnRedirectToLogin = context => Answer(context.Response, StatusCodes.Status401Unauthorized);
                options.Events.OnRedirectToAccessDenied = context => Answer(context.Response, StatusCodes.Status403Forbidden);
                options.Events.OnValidatePrincipal = ValidateAsync;
            })
            .AddOpenIdConnect(options =>
            {
                options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.Authority = authority;
                options.RequireHttpsMetadata = authority.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                // A public client: PKCE (on by default) instead of a secret.
                options.ClientId = client;
                options.ResponseType = OpenIdConnectResponseType.Code;
                // Query, with Lax cookies: the default form post needs SameSite=None, which plain HTTP in a LAN cannot have.
                options.ResponseMode = OpenIdConnectResponseMode.Query;
                options.CorrelationCookie.SameSite = SameSiteMode.Lax;
                options.CorrelationCookie.SecurePolicy = secure;
                options.NonceCookie.SameSite = SameSiteMode.Lax;
                options.NonceCookie.SecurePolicy = secure;
                // Who it is, nothing more: never the kodex scope, whose token opens the platform's own Kodex.
                options.Scope.Clear();
                options.Scope.Add("openid");
                options.Scope.Add("email");
                options.MapInboundClaims = false;
                options.DisableTelemetry = true;
                options.CallbackPath = "/api/sign-in/callback";
                options.SignedOutCallbackPath = "/api/sign-out/callback";
                options.RemoteSignOutPath = default;
                options.Events.OnRedirectToIdentityProvider = context =>
                {
                    context.ProtocolMessage.RedirectUri = publicUrl is null ? context.ProtocolMessage.RedirectUri : publicUrl + options.CallbackPath;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToIdentityProviderForSignOut = context =>
                {
                    context.ProtocolMessage.PostLogoutRedirectUri = publicUrl is null ? context.ProtocolMessage.PostLogoutRedirectUri : publicUrl + options.SignedOutCallbackPath;
                    return Task.CompletedTask;
                };
                options.Events.OnTokenValidated = SignInAsync;
                options.Events.OnRemoteFailure = context =>
                {
                    Log(context.HttpContext, context.Failure);
                    context.Response.Redirect(SignInPage + "?failed=1");
                    context.HandleResponse();
                    return Task.CompletedTask;
                };
            });
    }

    public static void MapWebSignIn(this WebApplication app)
    {
        app.MapGet("/api/sign-in", StartAsync).AllowAnonymous();
        // Leaves VITRUVIUS too: on a shared computer the next person must not enter with one click.
        app.MapGet("/api/sign-out", EndAsync).AllowAnonymous();
        // Drops only the cookie: a person who waits for admission goes on reading as anyone does.
        app.MapPost("/api/sign-out", () => Results.SignOut(authenticationSchemes: [CookieAuthenticationDefaults.AuthenticationScheme])).AllowAnonymous();
    }

    private static async Task StartAsync(HttpContext http, string? @return)
    {
        try
        {
            await http.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme, new() { RedirectUri = Local(@return), IsPersistent = true });
        }
        catch (InvalidOperationException e)
        {
            // The sign-in server does not answer.
            Log(http, e);
            http.Response.Redirect(SignInPage + "?failed=1");
        }
    }

    private static async Task EndAsync(HttpContext http)
    {
        // Before the cookie goes: it holds the id token that ends the session at VITRUVIUS without a question.
        try
        {
            await http.SignOutAsync(OpenIdConnectDefaults.AuthenticationScheme, new() { RedirectUri = SignInPage });
        }
        catch (InvalidOperationException e)
        {
            Log(http, e);
            http.Response.Redirect(SignInPage);
        }
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    private static async Task SignInAsync(TokenValidatedContext context)
    {
        var principal = context.Principal!;
        var account = principal.FindFirst("sub")?.Value;
        if (string.IsNullOrEmpty(account) || await Identity.PersonAsync(context.HttpContext, account, principal.FindFirst("email")?.Value) is not { } person)
        {
            context.Fail("The person is removed.");
            return;
        }
        context.Principal = person.Principal(CookieAuthenticationDefaults.AuthenticationScheme);
        context.Properties!.StoreTokens([new() { Name = "id_token", Value = context.TokenEndpointResponse!.IdToken }]);
    }

    // Looked up on every request, as with a key: a removed person is out at once, an admitted one is in.
    private static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var http = context.HttpContext;
        var database = http.RequestServices.GetRequiredService<KodexDbContext>();
        var id = context.Principal!.PersonId();
        var person = await database.Set<Person>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == id && !p.Removed, http.RequestAborted);
        if (person is null)
        {
            context.RejectPrincipal();
            return;
        }
        await person.SeenAsync(database, http.RequestServices.GetRequiredService<TimeProvider>(), http.RequestAborted);
        context.ReplacePrincipal(person.Principal(CookieAuthenticationDefaults.AuthenticationScheme));
    }

    private static string Local(string? url) =>
        url is ['/', ..] && !url.StartsWith("//", StringComparison.Ordinal) && !url.Contains('\\') && !url.Any(char.IsControl) ? url : "/search";

    private static Task Answer(HttpResponse response, int status)
    {
        response.StatusCode = status;
        return Task.CompletedTask;
    }

    private static void Log(HttpContext http, Exception? failure) =>
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(WebSignIn)).LogWarning(failure, "VITRUVIUS sign-in in the browser failed.");
}

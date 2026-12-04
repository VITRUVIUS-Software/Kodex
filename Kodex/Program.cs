using Kodex;
using System.Text.Encodings.Web;
using Kodex.Library;
using Kodex.Norms;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// Deploys run `migrate` as a separate step before the app starts.
if (args.Contains("migrate"))
{
    await Database.MigrateAsync(builder.Configuration.GetConnectionString("Kodex"));
    return;
}

builder.Services.AddAuthentication(NoSignIn.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, NoSignIn>(NoSignIn.SchemeName, null);
// Every endpoint needs a signed-in person unless it says otherwise.
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy(Settings.ReaderPolicy, policy => policy.AddRequirements(new ReaderRequirement()));
builder.Services.AddMemoryCache();
builder.Services.AddHealthChecks();
builder.Services.AddProblemDetails();
builder.Services.AddKodexDatabase(builder.Configuration.GetConnectionString("Kodex"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ScanState>();
builder.Services.AddScoped<LibraryScanner>();
builder.Services.AddHostedService<ScanLoop>();

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.MapHealthChecks("/health").AllowAnonymous();
app.MapInfo();
app.MapNorms();

app.Run();

/// <summary>Lets the tests start the whole service.</summary>
public partial class Program;

/// <summary>Nobody signs in yet; the scheme only answers a refused request with 401, so a client knows to sign in.</summary>
// ponytail: placeholder until access keys and VITRUVIUS sign-in become the schemes.
internal sealed class NoSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "None";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
}

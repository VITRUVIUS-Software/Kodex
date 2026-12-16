using Kodex;
using Kodex.Admin;
using Kodex.Library;
using Kodex.Marks;
using Kodex.Norms;
using Kodex.Packs;
using Kodex.People;
using Kodex.Platform;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);

// `admin add …` makes the first administrator on the same host, without a web server.
if (args.Length > 0 && args[0] == "admin")
{
    Environment.ExitCode = await AdminCommand.RunAsync(args[1..], builder.Configuration.GetConnectionString("Kodex"), Console.Out, CancellationToken.None);
    return;
}

// Deploys run `migrate` as a separate step before the app starts.
if (args.Contains("migrate"))
{
    await Database.MigrateAsync(builder.Configuration.GetConnectionString("Kodex"));
    return;
}

// One default scheme picks by the request: an access key, a VITRUVIUS token, the browser's cookie, or nothing (an anonymous reader).
const string signIn = "Kodex";
var authority = Identity.AuthorityOf(builder.Configuration);
var webClient = WebSignIn.ClientOf(builder.Configuration);
var authentication = builder.Services.AddAuthentication(signIn)
    .AddPolicyScheme(signIn, null, options => options.ForwardDefaultSelector = http =>
        authority is not null && KeyAuthentication.KeyOf(http.Request) is null && http.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? JwtBearerDefaults.AuthenticationScheme
            : webClient is not null && WebSignIn.Uses(http.Request)
            ? CookieAuthenticationDefaults.AuthenticationScheme
            // Without a key the key scheme answers "no result": anonymous, and its challenge is the 401.
            : KeyAuthentication.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, KeyAuthentication>(KeyAuthentication.SchemeName, null);
if (authority is not null)
{
    authentication.AddIdentity(authority, builder.Configuration);
    if (webClient is not null)
    {
        authentication.AddWebSignIn(authority, webClient, builder.Configuration);
        // In the database, not the container: an upgrade must not sign everyone out.
        builder.Services.AddDataProtection().PersistKeysToDbContext<KodexDbContext>();
    }
}
// Every endpoint needs an admitted person unless it says otherwise.
var person = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireClaim(Person.Claim).RequireClaim(Person.AdmittedClaim).Build();
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(person)
    .AddPolicy(Person.Policy, person)
    .AddPolicy(Person.AdminPolicy, policy => policy.Combine(person).RequireClaim(Person.AdminClaim))
    .AddPolicy(Settings.ReaderPolicy, policy => policy.AddRequirements(new ReaderRequirement()));
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, NotAdmittedResultHandler>();
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient(Organizations.HttpClient, client => client.Timeout = TimeSpan.FromSeconds(3));
builder.Services.AddScoped<Organizations>();
builder.Services.AddHealthChecks();
builder.Services.AddProblemDetails();
builder.Services.AddKodexDatabase(builder.Configuration.GetConnectionString("Kodex"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ScanState>();
// The model files are in the image (Dockerfile); without them search is by words alone.
builder.Services.AddSingleton(services => new Embeddings(
    services.GetRequiredService<IConfiguration>().GetValue("Kodex:Embeddings:Path", Path.Combine(AppContext.BaseDirectory, "model"))!, services.GetRequiredService<ILogger<Embeddings>>()));
builder.Services.AddScoped<LibraryScanner>();
builder.Services.AddHostedService<ScanLoop>();
builder.Services.AddHttpClient(ValiditySync.HttpClient, client => client.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<ValiditySyncState>();
builder.Services.AddHostedService<ValiditySync>();

// Half a setting would quietly make the whole instance one organization, and open what people share to strangers.
if (new[] { "ServerClientId", "ServerSecret" }.Count(name => !string.IsNullOrEmpty(builder.Configuration["Kodex:Identity:" + name])) is var given
    && (given == 1 || (given == 2 && authority is null)))
{
    throw new InvalidOperationException("Kodex:Identity:ServerClientId and ServerSecret go together, with Kodex:Identity:Authority.");
}

var app = builder.Build();

// Kept for an Identity server in the LAN, but the signing keys then come in clear: an operator should know.
if (authority?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true)
{
    app.Logger.LogWarning("VITRUVIUS sign-in at {Authority} is plain HTTP: its signing keys are fetched unencrypted. Use https:// outside a trusted network.", authority);
}

// The web app needs no sign-in to load: its files come before authentication. index.html is never cached, so a deploy
// reaches open tabs on their next load; the hashed files keep the default.
var web = new StaticFileOptions
{
    // Fonts and character maps of the PDF viewer (.pfb, .bcmap) have no type of their own; everything in wwwroot is ours to serve.
    ServeUnknownFileTypes = true,
    OnPrepareResponse = file =>
    {
        if (file.File.Name == "index.html")
        {
            file.Context.Response.Headers.CacheControl = "no-cache";
        }
    },
};
app.UseStaticFiles(web);
// A file that is not there (a chunk of an older build, asked by a tab left open across an upgrade) matches no route and would be refused
// as "sign in" by the person policy: say "not found". Every /api path has a route, so the API keeps its own answers.
app.Use(async (context, next) =>
{
    if (context.GetEndpoint() is null && HttpMethods.IsGet(context.Request.Method) && context.Request.Path.Value!.Contains('.'))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next(context);
});
app.UseAuthentication();
app.UseAuthorization();
app.MapHealthChecks("/health").AllowAnonymous();
app.MapInfo();
app.MapNorms();
app.MapPeople();
if (webClient is not null)
{
    app.MapWebSignIn();
}
app.MapMarks();
app.MapPacks();
app.MapAdmin();
app.MapSettings();
// An unknown API path is the API's own 404; any other path is a route of the app (a deep link, a refresh) and gets index.html.
app.MapFallback("/api/{**rest}", () => Result.Fail("not-found").ToProblem(StatusCodes.Status404NotFound)).AllowAnonymous();
app.MapFallbackToFile("index.html", web).AllowAnonymous();

app.Run();

/// <summary>Lets the tests start the whole service.</summary>
public partial class Program;

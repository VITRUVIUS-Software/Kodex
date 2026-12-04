using Kodex;
using Kodex.Library;
using Microsoft.AspNetCore.Authorization;

var builder = WebApplication.CreateBuilder(args);

// Deploys run `migrate` as a separate step before the app starts.
if (args.Contains("migrate"))
{
    await Database.MigrateAsync(builder.Configuration.GetConnectionString("Kodex"));
    return;
}

// Every endpoint needs a signed-in person unless it says otherwise.
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddHealthChecks();
builder.Services.AddProblemDetails();
builder.Services.AddKodexDatabase(builder.Configuration.GetConnectionString("Kodex"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ScanState>();
builder.Services.AddScoped<LibraryScanner>();
builder.Services.AddHostedService<ScanLoop>();

var app = builder.Build();

app.UseAuthorization();
app.MapHealthChecks("/health").AllowAnonymous();

app.Run();

/// <summary>Lets the tests start the whole service.</summary>
public partial class Program;

using Kodex;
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

var app = builder.Build();

app.UseAuthorization();
app.MapHealthChecks("/health").AllowAnonymous();

app.Run();

/// <summary>Lets the tests start the whole service.</summary>
public partial class Program;

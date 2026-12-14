using System.Reflection;
using Kodex.Library;
using Kodex.People;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Kodex.Norms;

/// <summary>What the sign-in page shows before anyone signs in: the instance name and whether reading is open; Kaska Studio also reads whether fragments may go to cloud models.</summary>
public static class InfoEndpoint
{
    private static readonly string version = typeof(InfoEndpoint).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

    public static void MapInfo(this WebApplication app) =>
        app.MapGet("/api/info", HandleAsync).AllowAnonymous();

    private static async Task<IResult> HandleAsync(KodexDbContext database, IMemoryCache cache, IConfiguration configuration, CancellationToken cancellationToken)
    {
        var settings = await Settings.ReadAsync(database, cache, cancellationToken);
        return Results.Json(new
        {
            name = settings.Name,
            version,
            documents = await database.Set<Document>().CountAsync(d => d.Status == Document.Indexed, cancellationToken),
            anonymousRead = settings.AnonymousRead,
            cloudFragments = settings.CloudFragments,
            sso = !string.IsNullOrEmpty(configuration["Kodex:Identity:Authority"]),
            webSignIn = WebSignIn.ClientOf(configuration) is not null,
        });
    }
}

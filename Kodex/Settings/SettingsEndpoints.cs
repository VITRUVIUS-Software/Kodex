using Kodex.People;
using Kodex.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Kodex;

public static class SettingsEndpoints
{
    public static void MapSettings(this WebApplication app)
    {
        var api = app.MapGroup("/api/admin/settings").RequireAuthorization(Person.AdminPolicy);
        api.MapGet("", ReadAsync);
        api.MapPut("", SaveAsync);
    }

    public sealed record SettingsInput(string? Name, bool? AnonymousRead, string? SsoAccess, int? ScanMinutes, bool? CloudFragments);

    private static async Task<IResult> ReadAsync(KodexDbContext database, IConfiguration configuration, CancellationToken cancellationToken)
    {
        // Straight from the table, not the cache: the admin edits what is stored.
        var settings = await database.Set<Settings>().AsNoTracking().SingleAsync(cancellationToken);
        return Results.Json(new { name = settings.Name, anonymousRead = settings.AnonymousRead, ssoAccess = settings.SsoAccess, scanMinutes = settings.ScanMinutes, cloudFragments = settings.CloudFragments, organizations = Organizations.Enabled(configuration) });
    }

    private static async Task<IResult> SaveAsync(SettingsInput input, KodexDbContext database, IMemoryCache cache, CancellationToken cancellationToken)
    {
        var name = input.Name?.Trim() ?? "";
        // Every field is required: a missing one must not quietly switch anonymous reading off.
        if (name.Length is < 1 or > 120 || input.AnonymousRead is not { } anonymousRead || input.ScanMinutes is not (>= 1 and <= 1440) || input.SsoAccess is not (Settings.SsoAll or Settings.SsoList) || input.CloudFragments is not { } cloudFragments)
        {
            return Result.Fail("settings-invalid").ToProblem();
        }
        var settings = await database.Set<Settings>().SingleAsync(cancellationToken);
        settings.Name = name;
        settings.AnonymousRead = anonymousRead;
        settings.SsoAccess = input.SsoAccess;
        settings.ScanMinutes = input.ScanMinutes.Value;
        settings.CloudFragments = cloudFragments;
        await database.SaveChangesAsync(cancellationToken);
        // Otherwise anonymous reading, the name and cloud fragments would lag up to 30 seconds behind on this instance.
        Settings.Forget(cache);
        return Results.NoContent();
    }
}

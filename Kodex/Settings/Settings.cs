using Kodex.People;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

// Namespace Kodex, not Kodex.Settings: a namespace named like the class would hide the class everywhere under Kodex.
namespace Kodex;

/// <summary>What an administrator sets for the whole instance. One row, created by <c>migrate</c>.</summary>
public sealed class Settings
{
    public const string ReaderPolicy = "Reader";
    public const string SsoAll = "all";
    public const string SsoList = "list";

    // Settings change seldom; reading them on every request would double the queries of a search.
    private static readonly TimeSpan keep = TimeSpan.FromSeconds(30);

    /// <summary>Always 1: the table holds the single row.</summary>
    public int Id { get; init; } = 1;

    public string Name { get; set; } = "Kodex";

    /// <summary>Anyone who can reach the instance reads the norms, without signing in.</summary>
    public bool AnonymousRead { get; set; }

    /// <summary><see cref="SsoAll"/>: anyone from VITRUVIUS sign-in gets in; <see cref="SsoList"/>: only people on the list.</summary>
    public string SsoAccess { get; set; } = SsoList;

    /// <summary>Minutes between library scans; 0 switches the timer off.</summary>
    public int ScanMinutes { get; set; } = 10;

    /// <summary>The organization lets Kaska Studio send fragments of the documents to cloud AI models. Kodex enforces nothing: Studio reads this from /api/info.</summary>
    public bool CloudFragments { get; set; }

    /// <summary>The settings as of at most 30 seconds ago. Whoever changes them calls <see cref="Forget"/>, so this instance sees the change at once.</summary>
    public static async Task<Settings> ReadAsync(KodexDbContext database, IMemoryCache cache, CancellationToken cancellationToken) =>
        (await cache.GetOrCreateAsync(typeof(Settings), async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = keep;
            return await database.Set<Settings>().AsNoTracking().SingleAsync(cancellationToken);
        }))!;

    public static void Forget(IMemoryCache cache) => cache.Remove(typeof(Settings));
}

/// <summary>Reading the norms: an admitted person, or anyone while <see cref="Settings.AnonymousRead"/> is on.</summary>
public sealed class ReaderRequirement : AuthorizationHandler<ReaderRequirement>, IAuthorizationRequirement
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ReaderRequirement requirement)
    {
        // Only endpoint routing calls this, with the request as the resource; anything else is refused.
        if (context.Resource is not HttpContext http)
        {
            return;
        }
        // A person waiting on the list is refused even when reading is open: 403 not-admitted, not anonymous reading.
        if (context.User.PersonId() is not null)
        {
            if (context.User.IsAdmitted())
            {
                context.Succeed(requirement);
            }
            return;
        }
        // A wrong or revoked key, or a cookie that ended, is not anonymous: the client must learn it (401), or a revoked tab would read on unnoticed.
        // The result is the one the authentication middleware already got; handlers keep it for the request.
        if ((await http.AuthenticateAsync()).Failure is not null || WebSignIn.Uses(http.Request))
        {
            return;
        }
        // Not failed otherwise: an unsigned visitor then gets a challenge (401), the sign-in page, not a 403.
        var services = http.RequestServices;
        if ((await Settings.ReadAsync(services.GetRequiredService<KodexDbContext>(), services.GetRequiredService<IMemoryCache>(), http.RequestAborted)).AnonymousRead)
        {
            context.Succeed(requirement);
        }
    }
}

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Kodex.People;

/// <summary>VITRUVIUS sign-in: an access token of the VITRUVIUS server signs in the person with that account.</summary>
public static class Identity
{
    /// <summary>Set when the instance uses VITRUVIUS sign-in; empty = keys only, and Kodex connects nowhere.</summary>
    public static string? AuthorityOf(IConfiguration configuration) =>
        configuration["Kodex:Identity:Authority"] is { Length: > 0 } authority ? authority : null;

    public static AuthenticationBuilder AddIdentity(this AuthenticationBuilder authentication, string authority, IConfiguration configuration) =>
        authentication.AddJwtBearer(options =>
        {
            // Discovery (/.well-known/openid-configuration) gives the issuer and the JWKS; keys are cached and refreshed.
            options.Authority = authority;
            options.RequireHttpsMetadata = authority.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            // Keep claim names as they are in the token: sub, amr.
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidAudience = configuration.GetValue("Kodex:Identity:Audience", "kodex"),
                ValidateLifetime = true,
                RequireExpirationTime = true,
                // Access tokens are `at+jwt`; an identity token or any other JWT is not one.
                ValidTypes = ["at+jwt"],
                ClockSkew = TimeSpan.FromSeconds(30),
            };
            options.Events = new JwtBearerEvents { OnTokenValidated = SignInAsync };
        });

    private static async Task SignInAsync(TokenValidatedContext context)
    {
        // A person's token has `amr` (how they signed in); a server token does not, and is no person here: 401.
        var principal = context.Principal!;
        var account = principal.FindFirst("sub")?.Value;
        if (!principal.HasClaim(claim => claim.Type == "amr" && claim.Value != "") || string.IsNullOrEmpty(account))
        {
            context.Fail("The token is not a person's.");
            return;
        }
        var services = context.HttpContext.RequestServices;
        var database = services.GetRequiredService<KodexDbContext>();
        var time = services.GetRequiredService<TimeProvider>();
        var cancellationToken = context.HttpContext.RequestAborted;
        var person = await database.Set<Person>().AsNoTracking().SingleOrDefaultAsync(p => p.AccountId == account, cancellationToken)
            ?? await AddAsync(database, services.GetRequiredService<IMemoryCache>(), time, account, cancellationToken);
        if (person.Removed)
        {
            context.Fail("The person is removed.");
            return;
        }
        await person.SeenAsync(database, time, cancellationToken);
        // The person, not the token, is who is signed in: the same claims as with a key.
        context.Principal = person.Principal(JwtBearerDefaults.AuthenticationScheme);
    }

    // The first sign-in of an account makes its person; in list mode it waits for an administrator.
    private static async Task<Person> AddAsync(KodexDbContext database, IMemoryCache cache, TimeProvider time, string account, CancellationToken cancellationToken)
    {
        var settings = await Settings.ReadAsync(database, cache, cancellationToken);
        var now = time.GetUtcNow();
        // ponytail: the name is the account id until an administrator sets it; plan 3 may take it from Identity.
        var person = new Person { AccountId = account, Name = account, Admitted = settings.SsoAccess == Settings.SsoAll, CreatedAt = now, LastSeenAt = now };
        database.Add(person);
        try
        {
            await database.SaveChangesAsync(cancellationToken);
            return person;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A page sends several requests at once: another one made the row first.
            database.ChangeTracker.Clear();
            return await database.Set<Person>().AsNoTracking().SingleAsync(p => p.AccountId == account, cancellationToken);
        }
    }
}

using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kodex.People;

/// <summary>Signs in a request that carries an access key in <c>Authorization: Bearer kdx_…</c>.</summary>
public sealed class KeyAuthentication : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "Key";

    private readonly KodexDbContext database;
    private readonly TimeProvider time;

    public KeyAuthentication(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        KodexDbContext database,
        TimeProvider time)
        : base(options, logger, encoder)
    {
        this.database = database;
        this.time = time;
    }

    /// <summary>The key in the request, or null when it carries none.</summary>
    public static string? KeyOf(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var token = header["Bearer ".Length..].Trim();
        return token.StartsWith(AccessKeys.Prefix, StringComparison.Ordinal) ? token : null;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!this.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }
        // Another bearer token reaches this scheme only when VITRUVIUS sign-in is off (it goes to JwtBearer otherwise):
        // a sign-in this instance does not take is a failed one (401), not an anonymous reader.
        if (KeyOf(this.Request) is not { } key)
        {
            return AuthenticateResult.Fail("Only access keys sign in here: VITRUVIUS sign-in is off.");
        }
        // Looked up on every request: a revoked key or a removed person is out at the next request, not when a cache expires.
        var hash = AccessKeys.Hash(key);
        var cancellationToken = this.Context.RequestAborted;
        var person = await this.database.Set<Person>().AsNoTracking().SingleOrDefaultAsync(p => p.KeyHash == hash, cancellationToken);
        // A key-shaped token is ours: unknown means wrong or revoked, and the client must learn it (401), not read on as anonymous.
        if (person is null || !AccessKeys.Matches(hash, person.KeyHash) || person.Removed)
        {
            return AuthenticateResult.Fail("The key does not work.");
        }
        await person.SeenAsync(this.database, this.time, cancellationToken);
        return AuthenticateResult.Success(new AuthenticationTicket(person.Principal(SchemeName), SchemeName));
    }
}

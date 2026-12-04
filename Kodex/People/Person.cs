using System.Security.Claims;
using Kodex.Platform;
using Microsoft.EntityFrameworkCore;

namespace Kodex.People;

/// <summary>Someone who signs in: with an access key, with a VITRUVIUS account, or both.</summary>
public sealed class Person
{
    public const string Policy = "Person";
    public const string AdminPolicy = "Admin";
    public const string Claim = "person";
    public const string AdmittedClaim = "admitted";
    public const string AdminClaim = "admin";

    private static readonly TimeSpan seenEvery = TimeSpan.FromMinutes(1);

    public Id Id { get; init; } = Id.New();

    public string Name { get; set; } = "";

    /// <summary>What the administrator noted about the person (a department, a phone).</summary>
    public string Note { get; set; } = "";

    public bool Admin { get; set; }

    /// <summary>On the list: a VITRUVIUS account that signed in while access is <see cref="Settings.SsoList"/> waits until an administrator admits it.</summary>
    public bool Admitted { get; set; }

    /// <summary>SHA-256 of the access key, hex; null = no key (never had one, or revoked).</summary>
    public string? KeyHash { get; set; }

    /// <summary>The key's last 4 characters, so the administrator can tell keys apart; the key itself is never stored.</summary>
    public string? KeyHint { get; set; }

    /// <summary>The VITRUVIUS account (<c>sub</c>).</summary>
    public string? AccountId { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? LastSeenAt { get; set; }

    /// <summary>Kept, not deleted: marks and packs still name their author.</summary>
    public bool Removed { get; set; }

    /// <summary>The signed-in principal of this person; claims carry the flags, so authorization reads no database.</summary>
    internal ClaimsPrincipal Principal(string scheme)
    {
        var claims = new List<Claim> { new(Claim, this.Id.ToString()) };
        if (this.Admitted)
        {
            claims.Add(new(AdmittedClaim, "true"));
        }
        if (this.Admin)
        {
            claims.Add(new(AdminClaim, "true"));
        }
        return new ClaimsPrincipal(new ClaimsIdentity(claims, scheme));
    }

    /// <summary>Notes the visit at most once a minute, so a busy reader does not write on every request.</summary>
    internal async Task SeenAsync(KodexDbContext database, TimeProvider time, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (this.LastSeenAt is null || now - this.LastSeenAt >= seenEvery)
        {
            await database.Set<Person>().Where(p => p.Id == this.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.LastSeenAt, now), cancellationToken);
        }
    }
}

public static class PersonClaims
{
    /// <summary>The signed-in person, or null for an anonymous reader.</summary>
    public static Id? PersonId(this ClaimsPrincipal principal) =>
        Id.TryParse(principal.FindFirst(Person.Claim)?.Value, out var id) ? id : null;

    internal static bool IsAdmitted(this ClaimsPrincipal principal) => principal.HasClaim(c => c.Type == Person.AdmittedClaim);

    internal static bool IsAdmin(this ClaimsPrincipal principal) => principal.HasClaim(c => c.Type == Person.AdminClaim);
}

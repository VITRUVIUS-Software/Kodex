using System.Security.Claims;
using Kodex.Platform;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.EntityFrameworkCore;

namespace Kodex.People;

public static class PeopleEndpoints
{
    public static void MapPeople(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization(Person.Policy);
        api.MapGet("/me", MeAsync);
        api.MapGet("/people", PeopleAsync);

        var admin = app.MapGroup("/api/admin/people").RequireAuthorization(Person.AdminPolicy);
        admin.MapGet("", ListAsync);
        admin.MapPost("", AddAsync);
        admin.MapPatch("/{id}", ChangeAsync);
        admin.MapDelete("/{id}", RemoveAsync);
        admin.MapPost("/{id}/key", NewKeyAsync);
        admin.MapDelete("/{id}/key", RevokeKeyAsync);
    }

    public sealed record PersonInput(string? Name, string? Note);

    /// <summary>Absent fields stay as they are.</summary>
    public sealed record PersonChange(string? Name, string? Note, bool? Admin, bool? Admitted);

    private static async Task<IResult> MeAsync(ClaimsPrincipal user, KodexDbContext database, Organizations organizations, CancellationToken cancellationToken)
    {
        var id = user.PersonId()!.Value;
        var mine = (await organizations.OfAsync(id, cancellationToken))?.Select(o => new { id = o.Id, name = o.Name });
        var me = await database.Set<Person>().Where(p => p.Id == id).Select(p => new { p.Name, p.Admin }).SingleAsync(cancellationToken);
        return Results.Json(new { id, name = me.Name, admin = me.Admin, organizations = mine });
    }

    // For the share picker: whom a mark or a pack can be shared with.
    private static async Task<IResult> PeopleAsync(ClaimsPrincipal user, KodexDbContext database, Organizations organizations, CancellationToken cancellationToken) =>
        Results.Json(await Visibility.Choosable(database, user.PersonId()!.Value, await organizations.OfAsync(user.PersonId(), cancellationToken)).OrderBy(p => p.Name)
            .Select(p => new { id = p.Id, name = p.Name }).ToListAsync(cancellationToken));

    // Those waiting first: the administrator opens the page to admit them.
    private static async Task<IResult> ListAsync(KodexDbContext database, CancellationToken cancellationToken) =>
        Results.Json(await database.Set<Person>().Where(p => !p.Removed).OrderBy(p => p.Admitted).ThenBy(p => p.Name)
            .Select(p => new
            {
                id = p.Id,
                name = p.Name,
                note = p.Note,
                admin = p.Admin,
                admitted = p.Admitted,
                signIn = p.AccountId != null ? "vitruvius" : "key",
                keyHint = p.KeyHint,
                lastSeenAt = p.LastSeenAt,
            })
            .ToListAsync(cancellationToken));

    private static async Task<IResult> AddAsync(PersonInput input, KodexDbContext database, TimeProvider time, CancellationToken cancellationToken)
    {
        var name = input.Name?.Trim() ?? "";
        if (!ValidName(name) || !ValidNote(input.Note))
        {
            return Invalid();
        }
        var (key, hash, hint) = AccessKeys.New();
        var person = new Person { Name = name, Note = input.Note?.Trim() ?? "", Admitted = true, KeyHash = hash, KeyHint = hint, CreatedAt = time.GetUtcNow() };
        database.Add(person);
        await database.SaveChangesAsync(cancellationToken);
        // The only time the key is seen: only its hash is stored.
        return Results.Json(new { id = person.Id, key }, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ChangeAsync(string id, PersonChange change, ClaimsPrincipal user, KodexDbContext database, CancellationToken cancellationToken)
    {
        var person = await FindAsync(id, database, cancellationToken);
        if (person is null)
        {
            return NotFound();
        }
        // The instance must keep an administrator; another one can still demote this one.
        if (person.Id == user.PersonId() && (change.Admin == false || change.Admitted == false))
        {
            return SelfChange();
        }
        var name = change.Name?.Trim() ?? person.Name;
        if (!ValidName(name) || !ValidNote(change.Note))
        {
            return Invalid();
        }
        person.Name = name;
        person.Note = change.Note?.Trim() ?? person.Note;
        person.Admin = change.Admin ?? person.Admin;
        person.Admitted = change.Admitted ?? person.Admitted;
        await database.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    // Kept, flagged: marks and packs still name their author. The person is looked up on every request, so the next one is 401.
    private static async Task<IResult> RemoveAsync(string id, ClaimsPrincipal user, KodexDbContext database, CancellationToken cancellationToken)
    {
        var person = await FindAsync(id, database, cancellationToken);
        if (person is null)
        {
            return NotFound();
        }
        if (person.Id == user.PersonId())
        {
            return SelfChange();
        }
        person.Removed = true;
        await database.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    /// <summary>Replaces the key, so a lost one stops working; a VITRUVIUS person may get one too.</summary>
    private static async Task<IResult> NewKeyAsync(string id, KodexDbContext database, CancellationToken cancellationToken)
    {
        var person = await FindAsync(id, database, cancellationToken);
        if (person is null)
        {
            return NotFound();
        }
        var (key, hash, hint) = AccessKeys.New();
        person.KeyHash = hash;
        person.KeyHint = hint;
        await database.SaveChangesAsync(cancellationToken);
        return Results.Json(new { key });
    }

    private static async Task<IResult> RevokeKeyAsync(string id, KodexDbContext database, CancellationToken cancellationToken)
    {
        var person = await FindAsync(id, database, cancellationToken);
        if (person is null)
        {
            return NotFound();
        }
        person.KeyHash = null;
        person.KeyHint = null;
        await database.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<Person?> FindAsync(string id, KodexDbContext database, CancellationToken cancellationToken) =>
        Id.TryParse(id, out var key) ? await database.Set<Person>().SingleOrDefaultAsync(p => p.Id == key && !p.Removed, cancellationToken) : null;

    private static bool ValidName(string name) => name.Length is >= 1 and <= 120;

    private static bool ValidNote(string? note) => note is null || note.Trim().Length <= 500;

    private static IResult NotFound() => Result.Fail("not-found").ToProblem(StatusCodes.Status404NotFound);

    private static IResult Invalid() => Result.Fail("person-invalid").ToProblem();

    private static IResult SelfChange() => Result.Fail("self-change").ToProblem();
}

/// <summary>A signed-in person not yet admitted gets <c>403 not-admitted</c>, so the client shows «waiting for an administrator», not a bare refusal.</summary>
internal sealed class NotAdmittedResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler standard = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult) =>
        authorizeResult.Forbidden && context.User.PersonId() is not null && !context.User.IsAdmitted()
            ? Result.Fail("not-admitted").ToProblem(StatusCodes.Status403Forbidden).ExecuteAsync(context)
            : this.standard.HandleAsync(next, context, policy, authorizeResult);
}

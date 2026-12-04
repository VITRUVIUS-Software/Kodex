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
    }

    private static async Task<IResult> MeAsync(ClaimsPrincipal user, KodexDbContext database, CancellationToken cancellationToken)
    {
        var id = user.PersonId()!.Value;
        var me = await database.Set<Person>().Where(p => p.Id == id).Select(p => new { id = p.Id, name = p.Name, admin = p.Admin })
            .SingleAsync(cancellationToken);
        return Results.Json(me);
    }

    // For the share picker: whom a mark or a pack can be shared with.
    private static async Task<IResult> PeopleAsync(KodexDbContext database, CancellationToken cancellationToken) =>
        Results.Json(await database.Set<Person>().Where(p => p.Admitted && !p.Removed).OrderBy(p => p.Name)
            .Select(p => new { id = p.Id, name = p.Name }).ToListAsync(cancellationToken));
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

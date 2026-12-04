using System.Security.Claims;
using Kodex.Library;
using Kodex.People;
using Kodex.Platform;
using Microsoft.EntityFrameworkCore;

namespace Kodex.Marks;

public static class MarksEndpoints
{
    private const int ListLimit = 200;

    public static void MapMarks(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization(Person.Policy);
        api.MapGet("/marks", ListAsync);
        api.MapPost("/marks", CreateAsync);
        api.MapPatch("/marks/{id}", ChangeAsync);
        api.MapDelete("/marks/{id}", DeleteAsync);
        api.MapGet("/favorites", FavoritesAsync);
        api.MapPut("/favorites/{documentId}", AddFavoriteAsync);
        api.MapDelete("/favorites/{documentId}", RemoveFavoriteAsync);
    }

    public sealed record MarkInput(Id DocumentId, int Page, string? Quote, string? Note, string? Visibility, Id[]? SharedWith);

    /// <summary>Absent fields stay as they are; an empty note removes it.</summary>
    public sealed record MarkChange(string? Note, string? Visibility, Id[]? SharedWith);

    /// <summary>The marks <paramref name="viewer"/> can see, narrowed and ordered by <paramref name="shape"/>, in the answer's shape.</summary>
    internal static Task<List<MarkView>> VisibleAsync(KodexDbContext database, Id viewer, Func<IQueryable<Mark>, IQueryable<Mark>> shape, CancellationToken cancellationToken) =>
        // Visibility first, so a limit in the shape counts only visible marks; the projection keeps the shape's order.
        shape(database.Set<Mark>().VisibleTo(database, viewer))
            .Select(m => new MarkView(
                m.Id,
                m.DocumentId,
                m.Page,
                m.Quote,
                m.Note,
                m.Visibility,
                m.SharedWith,
                new OwnerView(m.OwnerId, database.Set<Person>().Where(p => p.Id == m.OwnerId).Select(p => p.Name).First()),
                m.OwnerId == viewer,
                m.CreatedAt))
            .ToListAsync(cancellationToken);

    internal sealed record OwnerView(Id Id, string Name);

    internal sealed record MarkView(Id Id, Id DocumentId, int Page, string Quote, string? Note, string Visibility, Id[] SharedWith, OwnerView Owner, bool Mine, DateTimeOffset CreatedAt);

    private static async Task<IResult> ListAsync(string? document, ClaimsPrincipal user, KodexDbContext database, CancellationToken cancellationToken)
    {
        if (document is null)
        {
            return Results.Json(await VisibleAsync(database, user.PersonId()!.Value, marks => marks.OrderByDescending(m => m.CreatedAt).Take(ListLimit), cancellationToken));
        }
        // An id that is no id names no document: nothing is marked there.
        return Id.TryParse(document, out var documentId)
            ? Results.Json(await VisibleAsync(database, user.PersonId()!.Value, marks => marks.Where(m => m.DocumentId == documentId).OrderBy(m => m.Page).ThenBy(m => m.CreatedAt), cancellationToken))
            : Results.Json(Array.Empty<MarkView>());
    }

    private static async Task<IResult> CreateAsync(MarkInput input, ClaimsPrincipal user, KodexDbContext database, TimeProvider time, CancellationToken cancellationToken)
    {
        var pageCount = await database.Set<Document>().Where(d => d.Id == input.DocumentId && d.Status != Document.Missing)
            .Select(d => (int?)d.PageCount).FirstOrDefaultAsync(cancellationToken);
        if (pageCount is null)
        {
            return NotFound();
        }
        var visibility = input.Visibility ?? Visibility.Private;
        var sharedWith = await SharedWithAsync(database, visibility, input.SharedWith ?? [], cancellationToken);
        if (input.Page < 1 || input.Page > pageCount || string.IsNullOrWhiteSpace(input.Quote) || input.Quote.Length > Mark.QuoteLength
            || input.Note?.Length > Mark.NoteLength || sharedWith is null)
        {
            return Invalid();
        }
        var now = time.GetUtcNow();
        var mark = new Mark
        {
            DocumentId = input.DocumentId,
            Page = input.Page,
            Quote = input.Quote,
            Note = string.IsNullOrEmpty(input.Note) ? null : input.Note,
            OwnerId = user.PersonId()!.Value,
            Visibility = visibility,
            SharedWith = sharedWith,
            CreatedAt = now,
            UpdatedAt = now,
        };
        database.Add(mark);
        await database.SaveChangesAsync(cancellationToken);
        return Results.Json(new { id = mark.Id }, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ChangeAsync(string id, MarkChange change, ClaimsPrincipal user, KodexDbContext database, TimeProvider time, CancellationToken cancellationToken)
    {
        var (mark, refusal) = await OwnAsync(id, user, database, cancellationToken);
        if (mark is null)
        {
            return refusal!;
        }
        var visibility = change.Visibility ?? mark.Visibility;
        // Only a new list is checked: someone on the kept one may have been removed since, and a note edit must not fail for it.
        var sharedWith = change.SharedWith is null && visibility == Visibility.People
            ? mark.SharedWith
            : await SharedWithAsync(database, visibility, change.SharedWith ?? [], cancellationToken);
        if (change.Note?.Length > Mark.NoteLength || sharedWith is null)
        {
            return Invalid();
        }
        if (change.Note is not null)
        {
            mark.Note = change.Note == "" ? null : change.Note;
        }
        mark.Visibility = visibility;
        mark.SharedWith = sharedWith;
        mark.UpdatedAt = time.GetUtcNow();
        await database.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteAsync(string id, ClaimsPrincipal user, KodexDbContext database, CancellationToken cancellationToken)
    {
        var (mark, refusal) = await OwnAsync(id, user, database, cancellationToken);
        if (mark is null)
        {
            return refusal!;
        }
        database.Remove(mark);
        await database.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    // A mark the caller cannot see is not found, so its existence does not leak; one they see but do not own is not theirs to change.
    private static async Task<(Mark? Mark, IResult? Refusal)> OwnAsync(string id, ClaimsPrincipal user, KodexDbContext database, CancellationToken cancellationToken)
    {
        var me = user.PersonId()!.Value;
        var mark = Id.TryParse(id, out var key)
            ? await database.Set<Mark>().Where(m => m.Id == key).VisibleTo(database, me).FirstOrDefaultAsync(cancellationToken)
            : null;
        return mark is null ? (null, NotFound())
            : mark.OwnerId != me ? (null, Result.Fail("not-owner").ToProblem(StatusCodes.Status403Forbidden))
            : (mark, null);
    }

    /// <summary>The list to keep for <paramref name="visibility"/>, or null when it is not valid: only admitted, present people can be named.</summary>
    private static async Task<Id[]?> SharedWithAsync(KodexDbContext database, string visibility, Id[] sharedWith, CancellationToken cancellationToken)
    {
        if (visibility is not (Visibility.Private or Visibility.Organization or Visibility.People))
        {
            return null;
        }
        // Outside "people" the list means nothing: kept empty, so a later switch to "people" does not reveal the mark to a forgotten list.
        if (visibility != Visibility.People)
        {
            return [];
        }
        var ids = sharedWith.Distinct().ToArray();
        var known = await database.Set<Person>().CountAsync(p => ids.Contains(p.Id) && p.Admitted && !p.Removed, cancellationToken);
        return known == ids.Length ? ids : null;
    }

    private static async Task<IResult> FavoritesAsync(ClaimsPrincipal user, KodexDbContext database, CancellationToken cancellationToken)
    {
        var me = user.PersonId()!.Value;
        // A document gone from the library keeps its row, so the favourite still shows what it was.
        return Results.Json(await database.Set<Favorite>().Where(f => f.PersonId == me)
            .Join(database.Set<Document>(), f => f.DocumentId, d => d.Id, (f, d) => new { documentId = d.Id, designation = d.Designation, title = d.Title, addedAt = f.AddedAt })
            .OrderByDescending(f => f.addedAt)
            .ToListAsync(cancellationToken));
    }

    private static async Task<IResult> AddFavoriteAsync(string documentId, ClaimsPrincipal user, KodexDbContext database, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!Id.TryParse(documentId, out var key) || !await database.Set<Document>().AnyAsync(d => d.Id == key && d.Status != Document.Missing, cancellationToken))
        {
            return NotFound();
        }
        // Twice is the same as once, also from two tabs at once.
        await database.Database.ExecuteSqlAsync(
            $"insert into kodex.favorites (person_id, document_id, added_at) values ({user.PersonId()!.Value.Value}, {key.Value}, {time.GetUtcNow()}) on conflict do nothing",
            cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> RemoveFavoriteAsync(string documentId, ClaimsPrincipal user, KodexDbContext database, CancellationToken cancellationToken)
    {
        var me = user.PersonId()!.Value;
        if (Id.TryParse(documentId, out var key))
        {
            await database.Set<Favorite>().Where(f => f.PersonId == me && f.DocumentId == key).ExecuteDeleteAsync(cancellationToken);
        }
        return Results.NoContent();
    }

    private static IResult NotFound() => Result.Fail("not-found").ToProblem(StatusCodes.Status404NotFound);

    private static IResult Invalid() => Result.Fail("mark-invalid").ToProblem(StatusCodes.Status400BadRequest);
}

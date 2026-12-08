using System.Security.Claims;
using Kodex.Library;
using Kodex.People;
using Kodex.Platform;
using Microsoft.EntityFrameworkCore;

namespace Kodex.Marks;

public static class MarksEndpoints
{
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

    public sealed record MarkInput(Id DocumentId, int Page, string? Quote, string? Note, string? Visibility, Id[]? SharedWith, Id? OrganizationId);

    /// <summary>Absent fields stay as they are; an empty note removes it.</summary>
    public sealed record MarkChange(string? Note, string? Visibility, Id[]? SharedWith, Id? OrganizationId);

    /// <summary>The marks <paramref name="viewer"/> can see, narrowed and ordered by <paramref name="shape"/>, in the answer's shape.</summary>
    internal static async Task<List<MarkView>> VisibleAsync(KodexDbContext database, Organizations organizations, Id viewer, Func<IQueryable<Mark>, IQueryable<Mark>> shape, CancellationToken cancellationToken)
    {
        // Visibility first, so a limit in the shape counts only visible marks; the projection keeps the shape's order.
        var marks = await shape(database.Set<Mark>().VisibleTo(database, viewer, await organizations.OfAsync(viewer, cancellationToken)))
            .Select(m => new MarkView(
                m.Id,
                m.DocumentId,
                database.Set<Document>().Where(d => d.Id == m.DocumentId).Select(d => new DocumentView(d.Designation, d.Title, d.Status)).First(),
                m.Page,
                m.Quote,
                m.Note,
                m.Visibility,
                m.SharedWith,
                m.OrganizationId,
                new OwnerView(m.OwnerId, database.Set<Person>().Where(p => p.Id == m.OwnerId).Select(p => p.Name).First()),
                m.OwnerId == viewer,
                m.CreatedAt))
            .ToListAsync(cancellationToken);
        // Who else a mark is shared with is the owner's business, as for packs.
        return marks.ConvertAll(m => m.Mine ? m : m with { SharedWith = [] });
    }

    internal sealed record OwnerView(Id Id, string Name);

    /// <summary>What a list of marks needs to show the document without asking for it; <c>status</c> is <c>missing</c> once it is gone from the library.</summary>
    internal sealed record DocumentView(string? Designation, string Title, string Status);

    internal sealed record MarkView(Id Id, Id DocumentId, DocumentView Document, int Page, string Quote, string? Note, string Visibility, Id[] SharedWith, Id? OrganizationId, OwnerView Owner, bool Mine, DateTimeOffset CreatedAt);

    private static async Task<IResult> ListAsync(string? document, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, CancellationToken cancellationToken)
    {
        if (document is null)
        {
            // ponytail: all of them, so «Мои» and «Поделились со мной» are counted right; pages by tab once a person sees many thousands.
            return Results.Json(await VisibleAsync(database, organizations, user.PersonId()!.Value, marks => marks.OrderByDescending(m => m.CreatedAt), cancellationToken));
        }
        // An id that is no id names no document: nothing is marked there.
        return Id.TryParse(document, out var documentId)
            ? Results.Json(await VisibleAsync(database, organizations, user.PersonId()!.Value, marks => marks.Where(m => m.DocumentId == documentId).OrderBy(m => m.Page).ThenBy(m => m.CreatedAt), cancellationToken))
            : Results.Json(Array.Empty<MarkView>());
    }

    private static async Task<IResult> CreateAsync(MarkInput input, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, TimeProvider time, CancellationToken cancellationToken)
    {
        var pageCount = await database.Set<Document>().Where(d => d.Id == input.DocumentId && d.Status != Document.Missing)
            .Select(d => (int?)d.PageCount).FirstOrDefaultAsync(cancellationToken);
        if (pageCount is null)
        {
            return NotFound();
        }
        var me = user.PersonId()!.Value;
        var sharing = await Visibility.ResolveAsync(database, me, await organizations.OfAsync(me, cancellationToken), null, new(input.Visibility, input.SharedWith, input.OrganizationId), cancellationToken);
        if (input.Page < 1 || input.Page > pageCount || string.IsNullOrWhiteSpace(input.Quote) || input.Quote.Length > Mark.QuoteLength
            || input.Note?.Length > Mark.NoteLength || sharing is null)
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
            OwnerId = me,
            Visibility = sharing.Visibility,
            SharedWith = sharing.SharedWith,
            OrganizationId = sharing.OrganizationId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        database.Add(mark);
        await database.SaveChangesAsync(cancellationToken);
        return Results.Json(new { id = mark.Id }, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ChangeAsync(string id, MarkChange change, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, TimeProvider time, CancellationToken cancellationToken)
    {
        var (mark, refusal) = await OwnAsync(id, user, database, organizations, cancellationToken);
        if (mark is null)
        {
            return refusal!;
        }
        var sharing = await Visibility.ResolveAsync(database, mark.OwnerId, await organizations.OfAsync(mark.OwnerId, cancellationToken),
            new(mark.Visibility, mark.SharedWith, mark.OrganizationId), new(change.Visibility, change.SharedWith, change.OrganizationId), cancellationToken);
        if (change.Note?.Length > Mark.NoteLength || sharing is null)
        {
            return Invalid();
        }
        if (change.Note is not null)
        {
            mark.Note = change.Note == "" ? null : change.Note;
        }
        mark.Visibility = sharing.Visibility;
        mark.SharedWith = sharing.SharedWith;
        mark.OrganizationId = sharing.OrganizationId;
        mark.UpdatedAt = time.GetUtcNow();
        await database.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteAsync(string id, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, CancellationToken cancellationToken)
    {
        var (mark, refusal) = await OwnAsync(id, user, database, organizations, cancellationToken);
        if (mark is null)
        {
            return refusal!;
        }
        database.Remove(mark);
        await database.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    // A mark the caller cannot see is not found, so its existence does not leak; one they see but do not own is not theirs to change.
    private static async Task<(Mark? Mark, IResult? Refusal)> OwnAsync(string id, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, CancellationToken cancellationToken)
    {
        var me = user.PersonId()!.Value;
        var mark = Id.TryParse(id, out var key)
            ? await database.Set<Mark>().Where(m => m.Id == key).VisibleTo(database, me, await organizations.OfAsync(me, cancellationToken)).FirstOrDefaultAsync(cancellationToken)
            : null;
        return mark is null ? (null, NotFound())
            : mark.OwnerId != me ? (null, Result.Fail("not-owner").ToProblem(StatusCodes.Status403Forbidden))
            : (mark, null);
    }

    private static async Task<IResult> FavoritesAsync(ClaimsPrincipal user, KodexDbContext database, CancellationToken cancellationToken)
    {
        var me = user.PersonId()!.Value;
        // A document gone from the library keeps its row, so the favourite still shows what it was.
        return Results.Json(await database.Set<Favorite>().Where(f => f.PersonId == me)
            .Join(database.Set<Document>(), f => f.DocumentId, d => d.Id, (f, d) => new { documentId = d.Id, designation = d.Designation, title = d.Title, status = d.Status, addedAt = f.AddedAt })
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

using System.Security.Claims;
using Kodex.Library;
using Kodex.People;
using Kodex.Platform;
using Microsoft.EntityFrameworkCore;

namespace Kodex.Packs;

public static class PacksEndpoints
{
    public static void MapPacks(this WebApplication app)
    {
        // Studio and anonymous readers list packs as they read norms; changing them takes a person.
        app.MapGet("/api/packs", ListAsync).RequireAuthorization(Settings.ReaderPolicy);
        var api = app.MapGroup("/api/packs").RequireAuthorization(Person.Policy);
        api.MapPost("", CreateAsync);
        api.MapPatch("/{id}", ChangeAsync);
        api.MapDelete("/{id}", DeleteAsync);
        api.MapPut("/{id}/documents/{documentId}", AddDocumentAsync);
        api.MapDelete("/{id}/documents/{documentId}", RemoveDocumentAsync);
    }

    public sealed record PackInput(string? Name, string? Visibility, Id[]? SharedWith, Id? OrganizationId);

    /// <summary>Absent fields stay as they are.</summary>
    public sealed record PackChange(string? Name, string? Visibility, Id[]? SharedWith, Id? OrganizationId);

    internal sealed record OwnerView(Id Id, string Name);

    internal sealed record DocumentView(Id Id, string? Designation, string Title, string Section, string Status, string Validity, string? ReplacedBy, bool ValiditySynced, bool Ocr);

    internal sealed record PersonView(Id Id, string Name);

    /// <summary><see cref="SharedWith"/> is filled for the owner only: the people a pack is shared with are the owner's business.</summary>
    internal sealed record PackView(Id Id, string Name, string Visibility, OwnerView? Owner, bool Mine, IReadOnlyList<PersonView> SharedWith, Id? OrganizationId, IReadOnlyList<DocumentView> Documents);

    private static async Task<IResult> ListAsync(ClaimsPrincipal user, KodexDbContext database, Organizations organizations, CancellationToken cancellationToken)
    {
        var viewer = user.PersonId();
        var packs = await database.Set<Pack>().VisibleTo(database, viewer, await organizations.OfAsync(viewer, cancellationToken))
            .OrderBy(p => p.Name)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.Visibility,
                p.OwnerId,
                p.SharedWith,
                p.OrganizationId,
                OwnerName = database.Set<Person>().Where(x => x.Id == p.OwnerId).Select(x => x.Name).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        var ids = packs.Select(p => p.Id).ToList();
        // A missing document stays in its pack with its status, so the pack shows what is gone from the library.
        var documents = (await database.Set<PackDocument>().Where(e => ids.Contains(e.PackId))
            .Join(database.Set<Document>(), e => e.DocumentId, d => d.Id, (e, d) => new { e.PackId, Document = new DocumentView(d.Id, d.Designation, d.Title, d.Section, d.Status, d.Validity, d.ReplacedBy, d.ValiditySynced, d.Ocr == Document.OcrDone) })
            .ToListAsync(cancellationToken))
            .OrderBy(x => x.Document.Designation ?? x.Document.Title, StringComparer.Ordinal)
            .ToLookup(x => x.PackId, x => x.Document);
        bool Mine(Id? owner) => viewer is not null && owner == viewer;
        var named = packs.Where(p => Mine(p.OwnerId)).SelectMany(p => p.SharedWith).Distinct().ToList();
        // Removed people stay named: the owner sees who the pack still lists, as for marks.
        var names = await database.Set<Person>().Where(p => named.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken);
        return Results.Json(packs.Select(p => new PackView(
            p.Id,
            p.Name,
            p.Visibility,
            p.OwnerId is { } owner ? new OwnerView(owner, p.OwnerName ?? "") : null,
            Mine(p.OwnerId),
            Mine(p.OwnerId) ? p.SharedWith.Select(id => new PersonView(id, names.GetValueOrDefault(id, ""))).ToList() : [],
            p.OrganizationId,
            documents[p.Id].ToList())));
    }

    private static async Task<IResult> CreateAsync(PackInput input, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, TimeProvider time, CancellationToken cancellationToken)
    {
        if (input.Visibility == Visibility.Everyone && !user.IsAdmin())
        {
            return NotOwner();
        }
        var name = input.Name?.Trim();
        var me = user.PersonId()!.Value;
        var sharing = await SharingAsync(database, organizations, me, null, new(input.Visibility, input.SharedWith, input.OrganizationId), cancellationToken);
        if (!ValidName(name) || sharing is null)
        {
            return Invalid();
        }
        var now = time.GetUtcNow();
        var pack = new Pack
        {
            Name = name!,
            OwnerId = sharing.Visibility == Visibility.Everyone ? null : me,
            Visibility = sharing.Visibility,
            SharedWith = sharing.SharedWith,
            OrganizationId = sharing.OrganizationId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        database.Add(pack);
        await database.SaveChangesAsync(cancellationToken);
        return Results.Json(new { id = pack.Id }, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ChangeAsync(string id, PackChange change, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, TimeProvider time, CancellationToken cancellationToken)
    {
        var (pack, refusal) = await OwnAsync(id, user, database, organizations, cancellationToken);
        if (pack is null)
        {
            return refusal!;
        }
        var name = change.Name?.Trim() ?? pack.Name;
        var sharing = await SharingAsync(database, organizations, user.PersonId()!.Value, new(pack.Visibility, pack.SharedWith, pack.OrganizationId),
            new(change.Visibility, change.SharedWith, change.OrganizationId), cancellationToken);
        // A pack «для всех» has no owner and a personal one has one: a pack does not cross over, a new one is made instead.
        if (!ValidName(name) || sharing is null || (sharing.Visibility == Visibility.Everyone) != (pack.Visibility == Visibility.Everyone))
        {
            return Invalid();
        }
        pack.Name = name;
        pack.Visibility = sharing.Visibility;
        pack.SharedWith = sharing.SharedWith;
        pack.OrganizationId = sharing.OrganizationId;
        pack.UpdatedAt = time.GetUtcNow();
        await database.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteAsync(string id, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, CancellationToken cancellationToken)
    {
        var (pack, refusal) = await OwnAsync(id, user, database, organizations, cancellationToken);
        if (pack is null)
        {
            return refusal!;
        }
        // Its documents go with it (cascade in the database).
        database.Remove(pack);
        await database.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> AddDocumentAsync(string id, string documentId, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, TimeProvider time, CancellationToken cancellationToken)
    {
        var (pack, refusal) = await OwnAsync(id, user, database, organizations, cancellationToken);
        if (pack is null)
        {
            return refusal!;
        }
        if (!Id.TryParse(documentId, out var key) || !await database.Set<Document>().AnyAsync(d => d.Id == key && d.Status != Document.Missing, cancellationToken))
        {
            return NotFound();
        }
        // Twice is the same as once, also from two tabs at once.
        await database.Database.ExecuteSqlAsync(
            $"insert into kodex.pack_documents (pack_id, document_id, added_by, added_at) values ({pack.Id.Value}, {key.Value}, {user.PersonId()!.Value.Value}, {time.GetUtcNow()}) on conflict do nothing",
            cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> RemoveDocumentAsync(string id, string documentId, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, CancellationToken cancellationToken)
    {
        var (pack, refusal) = await OwnAsync(id, user, database, organizations, cancellationToken);
        if (pack is null)
        {
            return refusal!;
        }
        if (Id.TryParse(documentId, out var key))
        {
            await database.Set<PackDocument>().Where(e => e.PackId == pack.Id && e.DocumentId == key).ExecuteDeleteAsync(cancellationToken);
        }
        return Results.NoContent();
    }

    // A pack the caller cannot see is not found, so its existence does not leak. One they see is changed by its owner,
    // a pack «для всех» by any administrator; the people it is shared with only read it.
    private static async Task<(Pack? Pack, IResult? Refusal)> OwnAsync(string id, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, CancellationToken cancellationToken)
    {
        var me = user.PersonId()!.Value;
        var pack = Id.TryParse(id, out var key)
            ? await database.Set<Pack>().Where(p => p.Id == key).VisibleTo(database, me, await organizations.OfAsync(me, cancellationToken)).FirstOrDefaultAsync(cancellationToken)
            : null;
        return pack is null ? (null, NotFound())
            : (pack.OwnerId is null ? !user.IsAdmin() : pack.OwnerId != me) ? (null, NotOwner())
            : (pack, null);
    }

    private static async Task<Sharing?> SharingAsync(KodexDbContext database, Organizations organizations, Id me, Sharing? current, SharingInput input, CancellationToken cancellationToken) =>
        (input.Visibility ?? current?.Visibility) == Visibility.Everyone
            ? new(Visibility.Everyone, [], null)
            : await Visibility.ResolveAsync(database, me, await organizations.OfAsync(me, cancellationToken), current, input, cancellationToken);

    private static bool ValidName(string? name) => name is { Length: > 0 and <= Pack.NameLength };

    private static IResult NotFound() => Result.Fail("not-found").ToProblem(StatusCodes.Status404NotFound);

    private static IResult NotOwner() => Result.Fail("not-owner").ToProblem(StatusCodes.Status403Forbidden);

    private static IResult Invalid() => Result.Fail("pack-invalid").ToProblem(StatusCodes.Status400BadRequest);
}

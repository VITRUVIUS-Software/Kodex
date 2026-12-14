using System.Security.Claims;
using Kodex.Library;
using Kodex.Marks;
using Kodex.People;
using Kodex.Platform;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;

namespace Kodex.Norms;

public static class NormsEndpoints
{
    private static readonly FileExtensionContentTypeProvider contentTypes = new();

    public static void MapNorms(this WebApplication app)
    {
        var norms = app.MapGroup("/api/norms").RequireAuthorization(Settings.ReaderPolicy);
        norms.MapGet("/search", NormsSearch.HandleAsync);
        norms.MapGet("/sections", NormsSearch.SectionsAsync);
        norms.MapGet("/documents", NormsSearch.ListAsync);
        norms.MapGet("/documents/{id}", DocumentAsync);
        norms.MapGet("/documents/{id}/file", FileAsync);
        norms.MapGet("/documents/{id}/pages/{page:int}", PageAsync);
        norms.MapPut("/documents/{id}/validity", ValidityAsync).RequireAuthorization(Person.AdminPolicy);
        // Designations and statuses only, for other instances (ValiditySync): open even while reading needs a sign-in,
        // and given only where Kodex:ValidityPublish is on (Kodex VITRUVIUS): an organization's marks and notes stay its own.
        app.MapGet("/api/validity", GivenAsync).AllowAnonymous();
    }

    /// <summary>
    /// The statuses marked here by hand, of documents still in the library. Statuses taken from a source are not given on:
    /// an instance set as its own source, or two set as each other's, would keep a status alive after it was corrected.
    /// </summary>
    private static async Task<IResult> GivenAsync(KodexDbContext database, IConfiguration configuration, CancellationToken cancellationToken) =>
        !configuration.GetValue<bool>("Kodex:ValidityPublish") ? NotFound() : Results.Json(new
        {
            documents = await database.Set<Document>()
                .Where(d => d.Status != Document.Missing && !d.ValiditySynced && d.Validity != Document.InForce && d.DesignationKey != null)
                .OrderBy(d => d.DesignationKey).ThenBy(d => d.Path)
                .Select(d => new ValiditySync.Entry(d.Designation, d.DesignationKey, d.Validity, d.ReplacedBy, d.ValidityNote, d.ValiditySetAt))
                .ToListAsync(cancellationToken),
        });

    /// <summary>What an administrator says about a document's validity; <c>replacedBy</c> only with <c>replaced</c>.</summary>
    public sealed record ValidityInput(string? Validity, string? ReplacedBy, string? Note);

    // A missing document keeps its row (marks point to it) but is gone for readers.
    private static IQueryable<Document> Present(KodexDbContext database, string id) =>
        Id.TryParse(id, out var key)
            ? database.Set<Document>().Where(d => d.Id == key && d.Status != Document.Missing)
            : database.Set<Document>().Where(d => false);

    private static async Task<IResult> DocumentAsync(string id, KodexDbContext database, CancellationToken cancellationToken)
    {
        var document = await Present(database, id).AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        return document is null ? NotFound() : Results.Json(await CardAsync(document, database, cancellationToken));
    }

    private static async Task<object> CardAsync(Document document, KodexDbContext database, CancellationToken cancellationToken) =>
            new
            {
                id = document.Id,
                designation = document.Designation,
                title = document.Title,
                section = document.Section,
                sourceUrl = document.SourceUrl,
                fileName = FileName(document),
                entry = document.Entry,
                format = document.Format,
                status = document.Status,
                reason = document.Reason,
                pageCount = document.PageCount,
                sha256 = document.Sha256,
                validity = document.Validity,
                replacedBy = document.ReplacedBy,
                replacedById = await ReplacementAsync(document, database, cancellationToken),
                validityNote = document.ValidityNote,
                validitySetAt = document.ValiditySetAt,
                validitySynced = document.ValiditySynced,
                ocr = document.Ocr == Document.OcrDone,
            };

    /// <summary>The document in the library whose designation is the one typed in <see cref="Document.ReplacedBy"/>, if any; a readable one first.</summary>
    private static async Task<Id?> ReplacementAsync(Document document, KodexDbContext database, CancellationToken cancellationToken)
    {
        if (document.ReplacedBy is null || Designations.Key(document.ReplacedBy) is not { Length: > 0 } key)
        {
            return null;
        }
        var found = await database.Set<Document>()
            .Where(d => d.DesignationKey == key && d.Id != document.Id && d.Status != Document.Missing)
            .OrderBy(d => d.Status != Document.Indexed).ThenBy(d => d.Path)
            .Select(d => (Id?)d.Id).FirstOrDefaultAsync(cancellationToken);
        return found;
    }

    private static async Task<IResult> ValidityAsync(string id, ValidityInput input, ClaimsPrincipal user, KodexDbContext database, CancellationToken cancellationToken)
    {
        var validity = input.Validity?.Trim();
        if (validity is not (Document.InForce or Document.Replaced or Document.Withdrawn))
        {
            return Result.Fail("validity-invalid").ToProblem();
        }
        var replacedBy = Text(input.ReplacedBy);
        if (validity == Document.Replaced && replacedBy is null)
        {
            return Result.Fail("replaced-by-required").ToProblem();
        }
        if (replacedBy?.Length > Document.ReplacedByLength)
        {
            return Result.Fail("replaced-by-too-long").ToProblem();
        }
        var note = Text(input.Note);
        if (note?.Length > Document.ValidityNoteLength)
        {
            return Result.Fail("note-too-long").ToProblem();
        }
        var document = await Present(database, id).FirstOrDefaultAsync(cancellationToken);
        if (document is null)
        {
            return NotFound();
        }
        document.Validity = validity;
        // In force means nothing to add: a replacement or a note left from before would only mislead.
        document.ReplacedBy = validity == Document.Replaced ? replacedBy : null;
        document.ValidityNote = validity == Document.InForce ? null : note;
        document.ValiditySetBy = user.PersonId();
        document.ValiditySetAt = DateTimeOffset.UtcNow;
        // Marked here: the sync leaves it alone from now on.
        document.ValiditySynced = false;
        // All of them, changed or not: a sync may have written the row since it was read, and must not leave its note or flag on this mark.
        foreach (var property in Document.ValidityProperties)
        {
            database.Entry(document).Property(property).IsModified = true;
        }
        await database.SaveChangesAsync(cancellationToken);
        return Results.Json(await CardAsync(document, database, cancellationToken));
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static async Task<IResult> FileAsync(string id, KodexDbContext database, IConfiguration configuration, HttpContext http, CancellationToken cancellationToken)
    {
        var document = await Present(database, id).AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (document is null)
        {
            return NotFound();
        }
        var path = Path.Combine(configuration.GetValue("Kodex:Library", "/library")!, document.Path);
        var name = FileName(document);
        if (!contentTypes.TryGetContentType(name, out var contentType))
        {
            contentType = "application/octet-stream";
        }
        // Between scans the file may be gone already, or held by a copy in progress: the index says it is there, the disk does not.
        try
        {
            if (document.Entry is null)
            {
                var stream = File.OpenRead(path);
                return Results.Stream(stream, contentType, name, File.GetLastWriteTimeUtc(path), enableRangeProcessing: true);
            }
            // An entry is unpacked on the fly (the library is read-only); the archive stays open until the response is sent.
            var archive = Archives.Open(path);
            http.Response.RegisterForDispose(archive);
            // The declared size can lie, as in the scanner: stop at what it promised, and never past the scanner's limit.
            return archive.GetEntry(document.Entry) is { } entry
                ? Results.Stream(new LimitedStream(entry.Open(), Math.Min(entry.Length, LibraryScanner.MaxArchiveBytes)), contentType, name)
                : FileMissing();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return FileMissing();
        }
    }

    private static async Task<IResult> PageAsync(string id, int page, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, CancellationToken cancellationToken)
    {
        var document = await Present(database, id).Select(d => new { d.Id, d.Designation, d.PageCount, d.Validity, d.ReplacedBy, d.ValiditySynced, Ocr = d.Ocr == Document.OcrDone }).FirstOrDefaultAsync(cancellationToken);
        if (document is null)
        {
            return NotFound();
        }
        var text = page < 1 ? null : await database.Set<Page>().Where(p => p.DocumentId == document.Id && p.Number == page)
            .Select(p => p.Text).FirstOrDefaultAsync(cancellationToken);
        if (text is null)
        {
            return Result.Fail("page-not-found").ToProblem(StatusCodes.Status404NotFound);
        }
        // Marks belong to people: an anonymous reader gets the page without the field.
        if (user.PersonId() is not { } viewer)
        {
            return Results.Json(new { documentId = document.Id, designation = document.Designation, page, pageCount = document.PageCount, validity = document.Validity, replacedBy = document.ReplacedBy, validitySynced = document.ValiditySynced, ocr = document.Ocr, text });
        }
        var marks = await MarksEndpoints.VisibleAsync(database, organizations, viewer, all => all.Where(m => m.DocumentId == document.Id && m.Page == page).OrderBy(m => m.CreatedAt), cancellationToken);
        return Results.Json(new { documentId = document.Id, designation = document.Designation, page, pageCount = document.PageCount, validity = document.Validity, replacedBy = document.ReplacedBy, validitySynced = document.ValiditySynced, ocr = document.Ocr, text, marks });
    }

    private static string FileName(Document document) => Path.GetFileName(document.Entry ?? document.Path);

    private static IResult NotFound() => Result.Fail("not-found").ToProblem(StatusCodes.Status404NotFound);

    private static IResult FileMissing() => Result.Fail("file-missing").ToProblem(StatusCodes.Status404NotFound);
}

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
    }

    // A missing document keeps its row (marks point to it) but is gone for readers.
    private static IQueryable<Document> Present(KodexDbContext database, string id) =>
        Id.TryParse(id, out var key)
            ? database.Set<Document>().Where(d => d.Id == key && d.Status != Document.Missing)
            : database.Set<Document>().Where(d => false);

    private static async Task<IResult> DocumentAsync(string id, KodexDbContext database, CancellationToken cancellationToken)
    {
        var document = await Present(database, id).AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        return document is null
            ? NotFound()
            : Results.Json(new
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
            });
    }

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
        var document = await Present(database, id).Select(d => new { d.Id, d.Designation, d.PageCount }).FirstOrDefaultAsync(cancellationToken);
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
            return Results.Json(new { documentId = document.Id, designation = document.Designation, page, pageCount = document.PageCount, text });
        }
        var marks = await MarksEndpoints.VisibleAsync(database, organizations, viewer, all => all.Where(m => m.DocumentId == document.Id && m.Page == page).OrderBy(m => m.CreatedAt), cancellationToken);
        return Results.Json(new { documentId = document.Id, designation = document.Designation, page, pageCount = document.PageCount, text, marks });
    }

    private static string FileName(Document document) => Path.GetFileName(document.Entry ?? document.Path);

    private static IResult NotFound() => Result.Fail("not-found").ToProblem(StatusCodes.Status404NotFound);

    private static IResult FileMissing() => Result.Fail("file-missing").ToProblem(StatusCodes.Status404NotFound);
}

using System.Globalization;
using System.Text;
using Kodex.Library;
using Kodex.People;
using Kodex.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Kodex.Admin;

/// <summary>The state of the library and its index, the files that could not be read, and a scan on demand.</summary>
public static class AdminEndpoints
{
    public static void MapAdmin(this WebApplication app)
    {
        var api = app.MapGroup("/api/admin").RequireAuthorization(Person.AdminPolicy);
        api.MapGet("/state", StateAsync);
        api.MapGet("/problems", ProblemsAsync);
        api.MapGet("/problems.csv", ProblemsCsvAsync);
        api.MapPost("/scan", Scan);
    }

    internal sealed record Problem(Id Id, string Path, string? Entry, string Status, string? Reason, DateTimeOffset IndexedAt);

    private static async Task<IResult> StateAsync(ScanState scan, ValiditySyncState sync, IConfiguration configuration, KodexDbContext database, IMemoryCache cache, CancellationToken cancellationToken)
    {
        var counts = await database.Set<Document>().GroupBy(d => d.Status).Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Status, g => g.Count, cancellationToken);
        int Count(string status) => counts.GetValueOrDefault(status);
        var validity = await database.Set<Document>().Where(d => d.Status != Document.Missing && d.Validity != Document.InForce)
            .GroupBy(d => d.Validity).Select(g => new { Validity = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Validity, g => g.Count, cancellationToken);
        var ocr = await database.Set<Document>().Where(d => d.Ocr != null && (d.Status == Document.Indexed || d.Status == Document.Scan))
            .GroupBy(d => d.Ocr).Select(g => new { Ocr = g.Key!, Count = g.Count() })
            .ToDictionaryAsync(g => g.Ocr, g => g.Count, cancellationToken);
        return Results.Json(new
        {
            scan = new { running = scan.Running, total = scan.Total, done = scan.Done, current = scan.Current, recognizing = scan.Recognizing, embedding = scan.Embedding, page = scan.Page, pages = scan.Pages, startedAt = scan.StartedAt, finishedAt = scan.FinishedAt, nextAt = scan.NextAt, last = scan.Last },
            counts = new { indexed = Count(Document.Indexed), scan = Count(Document.Scan), unsupported = Count(Document.Unsupported), missing = Count(Document.Missing), replaced = validity.GetValueOrDefault(Document.Replaced), withdrawn = validity.GetValueOrDefault(Document.Withdrawn), recognized = ocr.GetValueOrDefault(Document.OcrDone), unrecognized = ocr.GetValueOrDefault(Document.OcrFailed), embedded = await database.Set<Document>().CountAsync(d => d.Status == Document.Indexed && d.EmbeddingModel == Embeddings.Model, cancellationToken) },
            pages = await database.Set<Page>().CountAsync(cancellationToken),
            databaseBytes = await database.Database.SqlQuery<long>($"select pg_database_size(current_database()) as \"Value\"").SingleAsync(cancellationToken),
            // Plain files only: an entry's Size is its archive's, which is counted once as the archive itself.
            libraryBytes = await database.Set<Document>().Where(d => d.Status != Document.Missing && d.Entry == null).SumAsync(d => d.Size, cancellationToken),
            scanMinutes = (await Settings.ReadAsync(database, cache, cancellationToken)).ScanMinutes,
            validitySync = ValiditySync.SourceOf(configuration) is { } source ? new { source, checkedAt = sync.CheckedAt, applied = sync.Applied, error = sync.Error } : null,
        });
    }

    private static async Task<IResult> ProblemsAsync(string? status, KodexDbContext database, CancellationToken cancellationToken) =>
        Results.Json(await ProblemsOfAsync(status, database, cancellationToken));

    private static async Task<IResult> ProblemsCsvAsync(string? status, KodexDbContext database, CancellationToken cancellationToken)
    {
        var csv = new StringBuilder("path,entry,status,reason,indexedAt\r\n");
        foreach (var p in await ProblemsOfAsync(status, database, cancellationToken))
        {
            csv.Append(CultureInfo.InvariantCulture, $"{Field(p.Path)},{Field(p.Entry)},{p.Status},{Field(p.Reason)},{p.IndexedAt:O}\r\n");
        }
        // The BOM makes Excel read the file as UTF-8, so Cyrillic names are not garbled.
        return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray(), "text/csv; charset=utf-8", "kodex-problems.csv");
    }

    // A file name starting with = + - @ would run as a formula in Excel; the apostrophe makes it text.
    private static string Field(string? value)
    {
        if (value is null)
        {
            return "";
        }
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0], StringComparison.Ordinal))
        {
            value = "'" + value;
        }
        // RFC 4180: quoted only when it has to be.
        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    private static Task<List<Problem>> ProblemsOfAsync(string? status, KodexDbContext database, CancellationToken cancellationToken)
    {
        var problems = database.Set<Document>().Where(d => d.Status == Document.Scan || d.Status == Document.Unsupported);
        if (status is Document.Scan or Document.Unsupported)
        {
            problems = problems.Where(d => d.Status == status);
        }
        return problems.OrderByDescending(d => d.IndexedAt).ThenBy(d => d.Path)
            .Select(d => new Problem(d.Id, d.Path, d.Entry, d.Status, d.Reason, d.IndexedAt)).ToListAsync(cancellationToken);
    }

    private static IResult Scan(ScanState state, IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, ILogger<ScanLoop> logger)
    {
        if (!state.TryStart())
        {
            return Result.Fail("scan-running").ToProblem(StatusCodes.Status409Conflict);
        }
        // Not tied to the request: the admin's page may close, the scan goes on until the service stops.
        _ = Task.Run(() => ScanLoop.RunHeldAsync(scopes, state, logger, lifetime.ApplicationStopping), CancellationToken.None);
        return Results.Accepted();
    }
}

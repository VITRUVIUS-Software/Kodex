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

    internal sealed record Problem(string Path, string? Entry, string Status, string? Reason, DateTimeOffset IndexedAt);

    private static async Task<IResult> StateAsync(ScanState scan, KodexDbContext database, IMemoryCache cache, CancellationToken cancellationToken)
    {
        var counts = await database.Set<Document>().GroupBy(d => d.Status).Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Status, g => g.Count, cancellationToken);
        int Count(string status) => counts.GetValueOrDefault(status);
        return Results.Json(new
        {
            scan = new { running = scan.Running, total = scan.Total, done = scan.Done, current = scan.Current, startedAt = scan.StartedAt, finishedAt = scan.FinishedAt, last = scan.Last },
            counts = new { indexed = Count(Document.Indexed), scan = Count(Document.Scan), unsupported = Count(Document.Unsupported), missing = Count(Document.Missing) },
            pages = await database.Set<Page>().CountAsync(cancellationToken),
            databaseBytes = await database.Database.SqlQuery<long>($"select pg_database_size(current_database()) as \"Value\"").SingleAsync(cancellationToken),
            // Plain files only: an entry's Size is its archive's, which is counted once as the archive itself.
            libraryBytes = await database.Set<Document>().Where(d => d.Status != Document.Missing && d.Entry == null).SumAsync(d => d.Size, cancellationToken),
            scanMinutes = (await Settings.ReadAsync(database, cache, cancellationToken)).ScanMinutes,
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

    // RFC 4180: quoted only when it has to be.
    private static string Field(string? value) =>
        value is null ? "" : value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;

    private static Task<List<Problem>> ProblemsOfAsync(string? status, KodexDbContext database, CancellationToken cancellationToken)
    {
        var problems = database.Set<Document>().Where(d => d.Status == Document.Scan || d.Status == Document.Unsupported);
        if (status is Document.Scan or Document.Unsupported)
        {
            problems = problems.Where(d => d.Status == status);
        }
        return problems.OrderByDescending(d => d.IndexedAt).ThenBy(d => d.Path)
            .Select(d => new Problem(d.Path, d.Entry, d.Status, d.Reason, d.IndexedAt)).ToListAsync(cancellationToken);
    }

    private static IResult Scan(ScanState state, IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, ILogger<ScanState> logger)
    {
        if (!state.TryStart())
        {
            return Result.Fail("scan-running").ToProblem(StatusCodes.Status409Conflict);
        }
        // Not tied to the request: the admin's page may close, the scan goes on until the service stops.
        _ = Task.Run(async () =>
        {
            var summary = new ScanSummary(0, 0, 0, 0, 0, "scan-stopped");
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                summary = await scope.ServiceProvider.GetRequiredService<LibraryScanner>().RunAsync(lifetime.ApplicationStopping);
                logger.LogInformation("Manual library scan: {Summary}", summary);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Manual library scan failed");
                summary = summary with { Error = "scan-failed" };
            }
            finally
            {
                // Always, or the state would say "running" forever and refuse every later scan.
                state.Finish(summary);
            }
        }, CancellationToken.None);
        return Results.Accepted();
    }
}

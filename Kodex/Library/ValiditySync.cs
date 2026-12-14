using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Kodex.Library;

/// <summary>What the last sync did; one per service. <see cref="Error"/> is a code: the statuses were left as they were.</summary>
public sealed class ValiditySyncState
{
    public DateTimeOffset? CheckedAt { get; set; }

    /// <summary>Documents whose validity now comes from the source.</summary>
    public int Applied { get; set; }

    public string? Error { get; set; }
}

/// <summary>
/// Takes validity from another Kodex (<c>Kodex:ValiditySource</c>, Kodex VITRUVIUS for an organization) when the service starts and then daily.
/// A document an administrator here marked is never touched; neither is one without a designation.
/// </summary>
public sealed class ValiditySync(IServiceProvider services, IConfiguration configuration) : BackgroundService
{
    public const string HttpClient = "ValiditySync";

    public const int MaxBytes = 5 * 1024 * 1024;

    private static readonly TimeSpan every = TimeSpan.FromHours(24);

    /// <summary>One status as the source gives it, see <c>GET /api/validity</c>.</summary>
    public sealed record Entry(string? Designation, string? DesignationKey, string? Validity, string? ReplacedBy, string? Note, DateTimeOffset? SetAt);

    private sealed record Answer(List<Entry>? Documents);

    /// <summary>The source's base address (without <c>/api</c>), or null: no sync.</summary>
    public static string? SourceOf(IConfiguration configuration) =>
        configuration["Kodex:ValiditySource"]?.Trim() is { Length: > 0 } source ? source : null;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (SourceOf(configuration) is null)
        {
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            await RunAsync(services, stoppingToken);
            await Task.Delay(every, stoppingToken);
        }
    }

    /// <summary>Asks the source once and applies its answer; any failure is logged and kept in <see cref="ValiditySyncState"/>, never thrown.</summary>
    public static async Task RunAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        if (SourceOf(services.GetRequiredService<IConfiguration>()) is not { } source)
        {
            return;
        }
        await using var scope = services.CreateAsyncScope();
        var state = scope.ServiceProvider.GetRequiredService<ValiditySyncState>();
        var database = scope.ServiceProvider.GetRequiredService<KodexDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<ValiditySync>>();
        try
        {
            var client = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClient);
            await ApplyAsync(database, await AskAsync(client, source, cancellationToken), cancellationToken);
            state.Applied = await database.Set<Document>().CountAsync(d => d.ValiditySynced && d.Status != Document.Missing, cancellationToken);
            state.Error = null;
            logger.LogInformation("Validity taken from {Source}: {Applied} documents", source, state.Applied);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            state.Error = e switch
            {
                InvalidDataException => "source-too-large",
                JsonException => "source-invalid",
                // Includes the client's timeout.
                HttpRequestException or OperationCanceledException => "source-unreachable",
                _ => "sync-failed",
            };
            logger.LogWarning(e, "Validity was not taken from {Source}: {Error}", source, state.Error);
        }
        state.CheckedAt = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
    }

    // The latest status of each designation key; anything off makes the whole answer refused, so a half-read list never resets statuses.
    // The key is made here from the designation: the source's own key comes from its version of Designations.Key, which may differ.
    private static async Task<Dictionary<string, Entry>> AskAsync(HttpClient client, string source, CancellationToken cancellationToken)
    {
        // The client's timeout ends with the headers; this one covers the body too, or a connection gone silent would hold the sync forever.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(client.Timeout);
        using var response = await client.GetAsync(source.TrimEnd('/') + "/api/validity", HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        response.EnsureSuccessStatusCode();
        await using var body = new LimitedStream(await response.Content.ReadAsStreamAsync(deadline.Token), MaxBytes);
        var answer = await JsonSerializer.DeserializeAsync<Answer>(body, JsonSerializerOptions.Web, deadline.Token);
        if (answer?.Documents is not { } documents)
        {
            throw new JsonException("No documents.");
        }
        foreach (var e in documents)
        {
            if (e is null || string.IsNullOrWhiteSpace(e.Designation) || Designations.Key(e.Designation).Length == 0 || e.SetAt is null
                || e.Validity is not (Document.Replaced or Document.Withdrawn)
                || (e.Validity == Document.Replaced) != !string.IsNullOrWhiteSpace(e.ReplacedBy)
                || e.ReplacedBy?.Length > Document.ReplacedByLength || e.Note?.Length > Document.ValidityNoteLength)
            {
                throw new JsonException($"Not a status: {e}.");
            }
        }
        // PostgreSQL takes only UTC; another source may send an offset.
        return documents.Select(e => e with { SetAt = e.SetAt!.Value.ToUniversalTime() })
            .GroupBy(e => Designations.Key(e.Designation!)).ToDictionary(g => g.Key, g => g.MaxBy(e => e.SetAt)!);
    }

    // Only the validity columns are written, and only while nobody here has marked the document: a scan writing the row,
    // or an administrator marking it meanwhile, is not undone (the condition is checked again on the row being updated;
    // a mark saved after this writes every validity column, see NormsEndpoints).
    private static async Task ApplyAsync(KodexDbContext database, Dictionary<string, Entry> source, CancellationToken cancellationToken)
    {
        var keys = source.Keys.ToArray();
        var documents = await database.Set<Document>().AsNoTracking()
            .Where(d => d.ValiditySetBy == null && (d.ValiditySynced || (d.DesignationKey != null && keys.Contains(d.DesignationKey))))
            .Select(d => new { d.Id, d.DesignationKey, d.Validity, d.ReplacedBy, d.ValidityNote, d.ValiditySetAt, d.ValiditySynced })
            .ToListAsync(cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        foreach (var d in documents)
        {
            // Gone from the source (it corrected a mistake), or the document lost its designation: in force again.
            var (validity, replacedBy, note, setAt, synced) = d.DesignationKey is not null && source.TryGetValue(d.DesignationKey, out var e)
                ? (e.Validity!, e.Validity == Document.Replaced ? e.ReplacedBy : null, e.Note, e.SetAt, true)
                : (Document.InForce, (string?)null, (string?)null, (DateTimeOffset?)null, false);
            if ((d.Validity, d.ReplacedBy, d.ValidityNote, d.ValiditySetAt, d.ValiditySynced) == (validity, replacedBy, note, setAt, synced))
            {
                continue;
            }
            await database.Set<Document>().Where(x => x.Id == d.Id && x.ValiditySetBy == null).ExecuteUpdateAsync(
                s => s.SetProperty(x => x.Validity, validity).SetProperty(x => x.ReplacedBy, replacedBy).SetProperty(x => x.ValidityNote, note)
                    .SetProperty(x => x.ValiditySetAt, setAt).SetProperty(x => x.ValiditySynced, synced),
                cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }
}

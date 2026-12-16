using System.Security.Claims;
using Kodex.Library;
using Kodex.Packs;
using Kodex.People;
using Kodex.Platform;
using Microsoft.EntityFrameworkCore;
using Pgvector;

namespace Kodex.Norms;

/// <summary><see cref="Validity"/> and <see cref="ReplacedBy"/>: whether the norm is in force (a replaced or withdrawn one is still found); <see cref="ValiditySynced"/>: taken from Kodex VITRUVIUS. <see cref="Ocr"/>: the text was recognized from a scan.</summary>
public sealed record NormHit(Id DocumentId, string? Designation, string Title, string Section, int? Page, string Snippet, string Validity, string? ReplacedBy, bool ValiditySynced, bool Ocr);

/// <summary>Row as the database returns it; the id is mapped to <see cref="Id"/> afterwards.</summary>
internal sealed record NormRow(Guid DocumentId, string? Designation, string Title, string Section, int? Page, string Snippet, string Validity, string? ReplacedBy, bool ValiditySynced, bool Ocr, double Distance);

internal sealed record SectionRow(string Section, int Count);

/// <summary>Looks up norms: by designation first, then by words and by meaning in the text. Only indexed documents: scans have no text, missing ones are gone.</summary>
public static class NormsSearch
{
    public const int MaxQuery = 200;
    // Pages by words and passages by meaning, each list this long, merged by their places in it (reciprocal rank fusion).
    private const int ListLength = 50;
    private const int Fusion = 60;
    private const int SnippetLength = 300;
    // Snippet contract for clients: text between U+E000 and U+E001 is a hit to highlight; everything else is plain
    // text (it may contain "<" or "&" from the norm itself) and must never be fed to an HTML renderer.
    // ponytail: the norms text is assumed to hold no private-use characters; strip them at scan if that changes.
    private const char Start = '';
    private const char Stop = '';

    /// <summary>
    /// <paramref name="pack"/>, <paramref name="section"/> and <paramref name="document"/> narrow the search; a pack the caller
    /// cannot see and a document gone from the library are not found.
    /// </summary>
    public static async Task<IResult> HandleAsync(string? q, int? limit, string? pack, string? section, string? document, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, Embeddings embeddings, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var query = q?.Trim() ?? "";
        if (query.Length is 0 or > MaxQuery)
        {
            return Result.Fail("query-invalid").ToProblem();
        }
        if (await PackAsync(pack, user, database, organizations, cancellationToken) is not { } packId)
        {
            return NotFound();
        }
        // No filter is matched by Guid.Empty or "": the flags, not null parameters, say whether to filter (Npgsql cannot type a bare null).
        var documentId = Guid.Empty;
        if (document is not null)
        {
            if (!Id.TryParse(document, out var documentKey) || !await database.Set<Document>().AnyAsync(d => d.Id == documentKey && d.Status != Document.Missing, cancellationToken))
            {
                return NotFound();
            }
            documentId = documentKey.Value;
        }
        var anyPack = pack is null;
        var anySection = section is null;
        var inSection = section ?? "";
        var anyDocument = document is null;
        var take = Math.Clamp(limit ?? 20, 1, 50);
        var (byKey, key, prefix, inner) = DesignationPattern(query);

        var byDesignation = !byKey ? [] : await database.Database.SqlQuery<NormRow>($"""
            select d.id as document_id, d.designation as designation, d.title as title, d.section as section,
                   1 as page, d.title as snippet, d.validity as validity, d.replaced_by as replaced_by, d.validity_synced as validity_synced, coalesce(d.ocr = 'done', false) as ocr,
                   0::float8 as distance
            from kodex.documents d
            where d.status = 'indexed' and (d.designation_key like {prefix} or d.designation_key like {inner})
              and ({anyPack} or exists (select 1 from kodex.pack_documents e where e.pack_id = {packId} and e.document_id = d.id))
              and ({anySection} or d.section = {inSection})
              and ({anyDocument} or d.id = {documentId})
            order by (d.designation_key = {key}) desc, (d.designation_key like {prefix}) desc, d.designation_key
            limit {take}
            """).ToListAsync(cancellationToken);
        // The weights in the vector put a title match above a body match.
        var byText = await database.Database.SqlQuery<NormRow>($"""
            select d.id as document_id, d.designation as designation, d.title as title, d.section as section,
                   p.number as page,
                   ts_headline('russian', p.text, p.query, 'MaxWords=40, MinWords=15, MaxFragments=1, StartSel=' || {Start} || ', StopSel=' || {Stop}) as snippet,
                   d.validity as validity, d.replaced_by as replaced_by, d.validity_synced as validity_synced, coalesce(d.ocr = 'done', false) as ocr,
                   0::float8 as distance
            from (
                select p.document_id, p.number, p.text, q.query, ts_rank(p.search, q.query) as rank
                from kodex.pages p
                join kodex.documents d on d.id = p.document_id
                cross join websearch_to_tsquery('russian', {query}) as q(query)
                where p.search @@ q.query and d.status = 'indexed'
                  and ({anyPack} or exists (select 1 from kodex.pack_documents e where e.pack_id = {packId} and e.document_id = d.id))
                  and ({anySection} or d.section = {inSection})
                  and ({anyDocument} or d.id = {documentId})
                order by rank desc
                limit {ListLength}
            ) p
            join kodex.documents d on d.id = p.document_id
            order by p.rank desc
            """).ToListAsync(cancellationToken);
        var byMeaning = new List<NormRow>();
        // A query that names a document wants that document: the nearest pages of others would only crowd it out.
        if (embeddings.Available && byDesignation.Count == 0)
        {
            try
            {
                var vector = new Vector(embeddings.Query(query));
                // Filters are applied while the index is walked, not after its first matches: otherwise a narrow filter finds next to nothing.
                await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
                await database.Database.ExecuteSqlRawAsync("set local hnsw.iterative_scan = relaxed_order", cancellationToken);
                // Only passages of this model: a query vector is not comparable with another model's. The snippet is the passage:
                // the words did not find it, so there is nothing to mark.
                byMeaning = await database.Database.SqlQuery<NormRow>($"""
                    with nearest as materialized (
                        select s.document_id, s.page, s.text, s.embedding <=> {vector} as distance
                        from kodex.passages s
                        join kodex.documents d on d.id = s.document_id
                        where d.status = 'indexed' and d.embedding_model = {Embeddings.Model}
                          and ({anyPack} or exists (select 1 from kodex.pack_documents e where e.pack_id = {packId} and e.document_id = d.id))
                          and ({anySection} or d.section = {inSection})
                          and ({anyDocument} or d.id = {documentId})
                        order by s.embedding <=> {vector}
                        limit {ListLength}
                    )
                    select d.id as document_id, d.designation as designation, d.title as title, d.section as section,
                           n.page as page, n.text as snippet,
                           d.validity as validity, d.replaced_by as replaced_by, d.validity_synced as validity_synced, coalesce(d.ocr = 'done', false) as ocr,
                           n.distance as distance
                    from nearest n
                    join kodex.documents d on d.id = n.document_id
                    order by n.distance
                    """).ToListAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // The model or pgvector failed (an older pgvector has no iterative scan): the words still answer.
                loggers.CreateLogger(typeof(NormsSearch).FullName!).LogWarning(e, "Search by meaning failed; the hits are by words only");
                byMeaning = [];
            }
        }

        return Results.Json(byDesignation.Concat(Fuse(byText, byMeaning, 1 - embeddings.Nearness)).Take(take).Select(row => new NormHit(new Id(row.DocumentId), row.Designation, row.Title, row.Section, row.Page, Cut(row.Snippet), row.Validity, row.ReplacedBy, row.ValiditySynced, row.Ocr)));
    }

    /// <summary>
    /// The sections of indexed documents with their counts, for the search filter; <paramref name="pack"/> narrows them as in search,
    /// and with <paramref name="q"/> only the documents the search finds are counted.
    /// </summary>
    public static async Task<IResult> SectionsAsync(string? q, string? pack, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, CancellationToken cancellationToken)
    {
        var query = q?.Trim() ?? "";
        if (query.Length > MaxQuery)
        {
            return Result.Fail("query-invalid").ToProblem();
        }
        if (await PackAsync(pack, user, database, organizations, cancellationToken) is not { } packId)
        {
            return NotFound();
        }
        var anyPack = pack is null;
        var anyText = query.Length == 0;
        var (byKey, _, prefix, inner) = DesignationPattern(query);
        return Results.Json(await database.Database.SqlQuery<SectionRow>($"""
            select d.section as section, count(*)::int as count
            from kodex.documents d
            where d.status = 'indexed'
              and ({anyPack} or exists (select 1 from kodex.pack_documents e where e.pack_id = {packId} and e.document_id = d.id))
              and ({anyText} or ({byKey} and (d.designation_key like {prefix} or d.designation_key like {inner}))
                or d.id in (select p.document_id from kodex.pages p where p.search @@ websearch_to_tsquery('russian', {query})))
            group by d.section
            order by d.section
            """).ToListAsync(cancellationToken));
    }

    /// <summary>The documents of a section or a pack by designation, to look through without a query. Scans and unreadable files are listed too: the file can be opened.</summary>
    public static async Task<IResult> ListAsync(string? pack, string? section, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, CancellationToken cancellationToken)
    {
        if (await PackAsync(pack, user, database, organizations, cancellationToken) is not { } packId)
        {
            return NotFound();
        }
        var documents = database.Set<Document>().Where(d => d.Status != Document.Missing);
        if (pack is not null)
        {
            var key = new Id(packId);
            documents = documents.Where(d => database.Set<PackDocument>().Any(e => e.PackId == key && e.DocumentId == d.Id));
        }
        if (section is not null)
        {
            documents = documents.Where(d => d.Section == section);
        }
        // ponytail: no paging, a library is about a thousand documents; page it when one has tens of thousands.
        return Results.Json(await documents.OrderBy(d => d.DesignationKey == null).ThenBy(d => d.DesignationKey).ThenBy(d => d.Title)
            .Select(d => new { id = d.Id, designation = d.Designation, title = d.Title, section = d.Section, status = d.Status, validity = d.Validity, replacedBy = d.ReplacedBy, validitySynced = d.ValiditySynced, ocr = d.Ocr == Document.OcrDone }).ToListAsync(cancellationToken));
    }

    // A designation is found by its start ("СП РК 2.04") and, once the query has a number of some length, from any of its parts:
    // people type "2.04-01" or "EN 1992-1-1", not the whole "СП РК EN 1992-1-1:2004/2011".
    private static (bool Use, string Key, string Prefix, string Inner) DesignationPattern(string query)
    {
        var key = Designations.Key(query);
        var escaped = key.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        var numbered = key.Length >= 3 && key.Any(char.IsDigit);
        return (key.Trim('-').Length > 0, key, escaped, numbered ? "%-" + escaped : escaped);
    }

    // Guid.Empty for no pack; null when the pack does not exist or the caller cannot see it (the same answer for both).
    private static async Task<Guid?> PackAsync(string? pack, ClaimsPrincipal user, KodexDbContext database, Organizations organizations, CancellationToken cancellationToken)
    {
        if (pack is null)
        {
            return Guid.Empty;
        }
        return Id.TryParse(pack, out var key) && await database.Set<Pack>().Where(p => p.Id == key).VisibleTo(database, user.PersonId(), await organizations.OfAsync(user.PersonId(), cancellationToken)).AnyAsync(cancellationToken)
            ? key.Value
            : null;
    }

    private static IResult NotFound() => Result.Fail("not-found").ToProblem(StatusCodes.Status404NotFound);

    // Each list gives a page 1 / (60 + its place): a page in both adds the two. The best passage stands for its page,
    // and a page the words found keeps their snippet. A list alone keeps its order. A page by meaning alone comes only if it is near:
    // the nearest pages of a query the norms do not answer are noise (their places still count for the pages the words found).
    private static IEnumerable<NormRow> Fuse(List<NormRow> byText, List<NormRow> byMeaning, double farthest)
    {
        var score = new Dictionary<(Guid, int?), double>();
        foreach (var list in new[] { byText, byMeaning.DistinctBy(r => (r.DocumentId, r.Page)).ToList() })
        {
            for (var rank = 0; rank < list.Count; rank++)
            {
                var key = (list[rank].DocumentId, list[rank].Page);
                score[key] = score.GetValueOrDefault(key) + 1.0 / (Fusion + rank + 1);
            }
        }
        return byText.Concat(byMeaning.Where(r => r.Distance <= farthest)).DistinctBy(r => (r.DocumentId, r.Page)).OrderByDescending(r => score[(r.DocumentId, r.Page)]);
    }

    private static string Cut(string text)
    {
        if (text.Length <= SnippetLength)
        {
            return text;
        }
        var end = char.IsHighSurrogate(text[SnippetLength - 1]) ? SnippetLength - 1 : SnippetLength;
        var cut = text[..end];
        // A hit cut in the middle keeps its closing mark.
        return cut.LastIndexOf(Start) > cut.LastIndexOf(Stop) ? cut + Stop : cut;
    }
}

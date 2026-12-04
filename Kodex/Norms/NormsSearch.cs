using System.Security.Claims;
using Kodex.Library;
using Kodex.Packs;
using Kodex.People;
using Kodex.Platform;
using Microsoft.EntityFrameworkCore;

namespace Kodex.Norms;

public sealed record NormHit(Id DocumentId, string? Designation, string Title, string Section, int? Page, string Snippet);

/// <summary>Row as the database returns it; the id is mapped to <see cref="Id"/> afterwards.</summary>
internal sealed record NormRow(Guid DocumentId, string? Designation, string Title, string Section, int? Page, string Snippet);

/// <summary>Looks up norms: by designation first, then by words in the text. Only indexed documents: scans have no text, missing ones are gone.</summary>
public static class NormsSearch
{
    public const int MaxQuery = 200;
    private const int SnippetLength = 300;
    // Snippet contract for clients: text between U+E000 and U+E001 is a hit to highlight; everything else is plain
    // text (it may contain "<" or "&" from the norm itself) and must never be fed to an HTML renderer.
    // ponytail: the norms text is assumed to hold no private-use characters; strip them at scan if that changes.
    private const char Start = '';
    private const char Stop = '';

    /// <summary><paramref name="pack"/> narrows the search to that pack's documents; a pack the caller cannot see is not found.</summary>
    public static async Task<IResult> HandleAsync(string? q, int? limit, string? pack, ClaimsPrincipal user, KodexDbContext database, CancellationToken cancellationToken)
    {
        var query = q?.Trim() ?? "";
        if (query.Length is 0 or > MaxQuery)
        {
            return Result.Fail("query-invalid").ToProblem();
        }
        // No pack is matched by Guid.Empty: the flag, not a null parameter, says whether to filter (Npgsql cannot type a bare null).
        var packId = Guid.Empty;
        if (pack is not null)
        {
            if (!Id.TryParse(pack, out var packKey) || !await database.Set<Pack>().Where(p => p.Id == packKey).VisibleTo(database, user.PersonId()).AnyAsync(cancellationToken))
            {
                return Result.Fail("not-found").ToProblem(StatusCodes.Status404NotFound);
            }
            packId = packKey.Value;
        }
        var all = pack is null;
        var take = Math.Clamp(limit ?? 20, 1, 50);
        var key = Designations.Key(query);
        var prefix = key.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

        var byDesignation = key.Trim('-').Length == 0 ? [] : await database.Database.SqlQuery<NormRow>($"""
            select d.id as document_id, d.designation as designation, d.title as title, d.section as section,
                   1 as page, d.title as snippet
            from kodex.documents d
            where d.status = 'indexed' and d.designation_key like {prefix}
              and ({all} or exists (select 1 from kodex.pack_documents e where e.pack_id = {packId} and e.document_id = d.id))
            order by (d.designation_key = {key}) desc, d.designation_key
            limit {take}
            """).ToListAsync(cancellationToken);
        // The weights in the vector put a title match above a body match.
        var byText = await database.Database.SqlQuery<NormRow>($"""
            select d.id as document_id, d.designation as designation, d.title as title, d.section as section,
                   p.number as page,
                   ts_headline('russian', p.text, p.query, 'MaxWords=40, MinWords=15, MaxFragments=1, StartSel=' || {Start} || ', StopSel=' || {Stop}) as snippet
            from (
                select p.document_id, p.number, p.text, q.query, ts_rank(p.search, q.query) as rank
                from kodex.pages p, websearch_to_tsquery('russian', {query}) as q(query)
                where p.search @@ q.query
                  and ({all} or exists (select 1 from kodex.pack_documents e where e.pack_id = {packId} and e.document_id = p.document_id))
                order by rank desc
                limit {take}
            ) p
            join kodex.documents d on d.id = p.document_id
            where d.status = 'indexed'
            order by p.rank desc
            """).ToListAsync(cancellationToken);

        return Results.Json(byDesignation.Concat(byText).Take(take).Select(row => new NormHit(new Id(row.DocumentId), row.Designation, row.Title, row.Section, row.Page, Cut(row.Snippet))));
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

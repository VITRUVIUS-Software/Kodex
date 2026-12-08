using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Kodex.Marks;
using Kodex.People;
using Kodex.Platform;
using Kodex.Tests.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kodex.Tests;

// Scans: shares the index with the other library tests.
[Collection(nameof(LibraryApp))]
public sealed class MarksTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly KodexDatabase database;

    public MarksTests(KodexDatabase database)
    {
        this.database = database;
    }

    [Fact]
    public async Task Private_mark_is_seen_by_its_owner_only()
    {
        await using var world = await World.StartAsync(this.database);
        var mark = await world.MarkAsync(world.A, new { documentId = world.Document, page = 1, quote = "Бетон класса B25", note = "проверить" });

        var mine = await ListAsync(world.A, $"/api/marks?document={world.Document}");
        var only = Assert.Single(mine);
        Assert.Equal(mark, only!["id"]!.GetValue<string>());
        Assert.Equal(world.Document, only["documentId"]!.GetValue<string>());
        Assert.Equal(1, only["page"]!.GetValue<int>());
        Assert.Equal("Бетон класса B25", only["quote"]!.GetValue<string>());
        Assert.Equal("проверить", only["note"]!.GetValue<string>());
        Assert.Equal("private", only["visibility"]!.GetValue<string>());
        Assert.Empty(only["sharedWith"]!.AsArray());
        Assert.Equal(world.AId.ToString(), only["owner"]!["id"]!.GetValue<string>());
        Assert.Equal("Айгуль", only["owner"]!["name"]!.GetValue<string>());
        Assert.True(only["mine"]!.GetValue<bool>());
        Assert.NotNull(only["createdAt"]);

        Assert.Empty(await ListAsync(world.B, $"/api/marks?document={world.Document}"));
        Assert.Empty(await ListAsync(world.B, "/api/marks"));
        await ExpectAsync(await world.B.PatchAsJsonAsync($"/api/marks/{mark}", new { note = "чужое" }, Ct), HttpStatusCode.NotFound, "not-found");
        await ExpectAsync(await world.B.DeleteAsync($"/api/marks/{mark}", Ct), HttpStatusCode.NotFound, "not-found");
        Assert.Equal("проверить", Assert.Single(await ListAsync(world.A, "/api/marks"))!["note"]!.GetValue<string>());
    }

    [Fact]
    public async Task Organization_mark_is_seen_by_everyone_signed_in()
    {
        await using var world = await World.StartAsync(this.database);
        var mark = await world.MarkAsync(world.A, new { documentId = world.Document, page = 2, quote = "Арматура A500", visibility = "organization", sharedWith = new[] { world.CId } });

        var seen = Assert.Single(await ListAsync(world.B, "/api/marks"));
        Assert.Equal(mark, seen!["id"]!.GetValue<string>());
        Assert.False(seen["mine"]!.GetValue<bool>());
        // sharedWith means nothing outside "people", so it is not kept.
        Assert.Empty(seen["sharedWith"]!.AsArray());
        Assert.Single(await ListAsync(world.C, $"/api/marks?document={world.Document}"));

        await ExpectAsync(await world.B.DeleteAsync($"/api/marks/{mark}", Ct), HttpStatusCode.Forbidden, "not-owner");
        await ExpectAsync(await world.B.PatchAsJsonAsync($"/api/marks/{mark}", new { visibility = "private" }, Ct), HttpStatusCode.Forbidden, "not-owner");

        // The owner narrows it: the others lose it.
        await ExpectAsync(await world.A.PatchAsJsonAsync($"/api/marks/{mark}", new { visibility = "private", note = "только мне" }, Ct), HttpStatusCode.NoContent);
        Assert.Empty(await ListAsync(world.B, "/api/marks"));
        Assert.Equal("только мне", Assert.Single(await ListAsync(world.A, "/api/marks"))!["note"]!.GetValue<string>());

        using var deleted = await world.A.DeleteAsync($"/api/marks/{mark}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await ListAsync(world.A, "/api/marks"));
    }

    [Fact]
    public async Task People_mark_is_seen_by_the_listed_people()
    {
        await using var world = await World.StartAsync(this.database);
        var mark = await world.MarkAsync(world.A, new { documentId = world.Document, page = 1, quote = "Защитный слой", visibility = "people", sharedWith = new[] { world.BId } });

        var seen = Assert.Single(await ListAsync(world.B, "/api/marks"));
        Assert.Equal(mark, seen!["id"]!.GetValue<string>());
        // Who else it is shared with is the owner's business: B sees an empty list, A the whole one.
        Assert.Empty(seen["sharedWith"]!.AsArray());
        Assert.Equal([world.BId.ToString()], Assert.Single(await ListAsync(world.A, "/api/marks"))!["sharedWith"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Empty(await ListAsync(world.C, "/api/marks"));

        // Moved from B to C.
        await ExpectAsync(await world.A.PatchAsJsonAsync($"/api/marks/{mark}", new { sharedWith = new[] { world.CId } }, Ct), HttpStatusCode.NoContent);
        Assert.Empty(await ListAsync(world.B, "/api/marks"));
        Assert.Single(await ListAsync(world.C, "/api/marks"));

        // C leaves: the note can still be changed, the list is kept as it is.
        await world.Library.ExecuteAsync($"update kodex.people set removed = true where id = '{world.CId}'");
        await ExpectAsync(await world.A.PatchAsJsonAsync($"/api/marks/{mark}", new { note = "после ухода" }, Ct), HttpStatusCode.NoContent);
        await ExpectAsync(await world.A.PatchAsJsonAsync($"/api/marks/{mark}", new { sharedWith = new[] { world.CId } }, Ct), HttpStatusCode.BadRequest, "mark-invalid");
    }

    [Fact]
    public async Task Page_answer_carries_the_page_marks()
    {
        await using var world = await World.StartAsync(this.database);
        var mark = await world.MarkAsync(world.A, new { documentId = world.Document, page = 1, quote = "Первая", visibility = "organization" });
        await world.MarkAsync(world.C, new { documentId = world.Document, page = 1, quote = "Чужая личная" });

        var first = await ReadAsync(world.B, $"/api/norms/documents/{world.Document}/pages/1");
        var only = Assert.Single(first["marks"]!.AsArray());
        Assert.Equal(mark, only!["id"]!.GetValue<string>());
        Assert.Equal("Айгуль", only["owner"]!["name"]!.GetValue<string>());
        Assert.Empty((await ReadAsync(world.B, $"/api/norms/documents/{world.Document}/pages/2"))["marks"]!.AsArray());

        // An anonymous reader gets the page without marks.
        await world.Library.ExecuteAsync("update kodex.settings set anonymous_read = true");
        using var anonymous = world.Library.App.CreateClient();
        var page = await ReadAsync(anonymous, $"/api/norms/documents/{world.Document}/pages/1");
        Assert.Null(page["marks"]);
        Assert.NotNull(page["text"]);
    }

    [Fact]
    public async Task Removed_owner_marks_are_hidden()
    {
        await using var world = await World.StartAsync(this.database);
        await world.MarkAsync(world.A, new { documentId = world.Document, page = 1, quote = "Общая", visibility = "organization" });
        await world.MarkAsync(world.A, new { documentId = world.Document, page = 1, quote = "Для Б", visibility = "people", sharedWith = new[] { world.BId } });
        Assert.Equal(2, (await ListAsync(world.B, "/api/marks")).Count);

        await world.Library.ExecuteAsync($"update kodex.people set removed = true where id = '{world.AId}'");

        Assert.Empty(await ListAsync(world.B, "/api/marks"));
        Assert.Empty(await ListAsync(world.B, $"/api/marks?document={world.Document}"));
        Assert.Empty((await ReadAsync(world.B, $"/api/norms/documents/{world.Document}/pages/1"))["marks"]!.AsArray());
    }

    [Fact]
    public async Task Mark_on_a_page_out_of_range_is_invalid()
    {
        await using var world = await World.StartAsync(this.database);
        foreach (var page in new[] { 0, 3, -1 })
        {
            await ExpectAsync(await world.A.PostAsJsonAsync("/api/marks", new { documentId = world.Document, page, quote = "x" }, Ct), HttpStatusCode.BadRequest, "mark-invalid");
        }
        object[] invalid =
        [
            new { documentId = world.Document, page = 1, quote = new string('x', 2001) },
            new { documentId = world.Document, page = 1, quote = "x", note = new string('x', 4001) },
            new { documentId = world.Document, page = 1, quote = "" },
            new { documentId = world.Document, page = 1, quote = "x", visibility = "everyone" },
            new { documentId = world.Document, page = 1, quote = "x", visibility = "people", sharedWith = new[] { Guid.NewGuid() } },
        ];
        foreach (var body in invalid)
        {
            await ExpectAsync(await world.A.PostAsJsonAsync("/api/marks", body, Ct), HttpStatusCode.BadRequest, "mark-invalid");
        }
        // Not to a removed person either.
        await world.Library.ExecuteAsync($"update kodex.people set removed = true where id = '{world.CId}'");
        await ExpectAsync(await world.A.PostAsJsonAsync("/api/marks", new { documentId = world.Document, page = 1, quote = "x", visibility = "people", sharedWith = new[] { world.CId } }, Ct), HttpStatusCode.BadRequest, "mark-invalid");
        await ExpectAsync(await world.A.PostAsJsonAsync("/api/marks", new { documentId = Guid.NewGuid(), page = 1, quote = "x" }, Ct), HttpStatusCode.NotFound, "not-found");

        var mark = await world.MarkAsync(world.A, new { documentId = world.Document, page = 2, quote = new string('x', 2000), note = new string('x', 4000) });
        await ExpectAsync(await world.A.PatchAsJsonAsync($"/api/marks/{mark}", new { visibility = "everyone" }, Ct), HttpStatusCode.BadRequest, "mark-invalid");
        await ExpectAsync(await world.A.PatchAsJsonAsync($"/api/marks/{mark}", new { note = new string('x', 4001) }, Ct), HttpStatusCode.BadRequest, "mark-invalid");
        await ExpectAsync(await world.A.PatchAsJsonAsync($"/api/marks/{Guid.NewGuid()}", new { note = "x" }, Ct), HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task Mark_on_a_missing_document_stays_listed()
    {
        await using var world = await World.StartAsync(this.database);
        await world.MarkAsync(world.A, new { documentId = world.Document, page = 1, quote = "Останется" });
        await world.Library.ExecuteAsync($"update kodex.documents set status = 'missing' where id = '{world.Document}'");

        // Listed with the document's name and its status, so the reader need not ask for the document.
        var document = Assert.Single(await ListAsync(world.A, "/api/marks"))!["document"]!;
        Assert.Equal("СП РК 77.61-1-2077", document["designation"]!.GetValue<string>());
        Assert.Equal("Бетонные конструкции", document["title"]!.GetValue<string>());
        Assert.Equal("missing", document["status"]!.GetValue<string>());
        await ExpectAsync(await world.A.PostAsJsonAsync("/api/marks", new { documentId = world.Document, page = 1, quote = "x" }, Ct), HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task Favorites_round_trip()
    {
        await using var world = await World.StartAsync(this.database);
        Assert.Empty(await ListAsync(world.A, "/api/favorites"));

        await ExpectAsync(await world.A.PutAsync($"/api/favorites/{world.Document}", null, Ct), HttpStatusCode.NoContent);
        // Twice is the same as once.
        await ExpectAsync(await world.A.PutAsync($"/api/favorites/{world.Document}", null, Ct), HttpStatusCode.NoContent);
        var favorite = Assert.Single(await ListAsync(world.A, "/api/favorites"));
        Assert.Equal(world.Document, favorite!["documentId"]!.GetValue<string>());
        Assert.Equal("СП РК 77.61-1-2077", favorite["designation"]!.GetValue<string>());
        Assert.Equal("Бетонные конструкции", favorite["title"]!.GetValue<string>());
        Assert.Equal("indexed", favorite["status"]!.GetValue<string>());
        Assert.NotNull(favorite["addedAt"]);
        // Each person has their own.
        Assert.Empty(await ListAsync(world.B, "/api/favorites"));

        await ExpectAsync(await world.A.PutAsync($"/api/favorites/{Guid.NewGuid()}", null, Ct), HttpStatusCode.NotFound, "not-found");

        // A document gone from the library stays on the list, and cannot be added again.
        await world.Library.ExecuteAsync($"update kodex.documents set status = 'missing' where id = '{world.Document}'");
        var kept = Assert.Single(await ListAsync(world.A, "/api/favorites"));
        Assert.Equal("СП РК 77.61-1-2077", kept!["designation"]!.GetValue<string>());
        Assert.Equal("missing", kept["status"]!.GetValue<string>());
        await ExpectAsync(await world.B.PutAsync($"/api/favorites/{world.Document}", null, Ct), HttpStatusCode.NotFound, "not-found");

        await ExpectAsync(await world.A.DeleteAsync($"/api/favorites/{world.Document}", Ct), HttpStatusCode.NoContent);
        Assert.Empty(await ListAsync(world.A, "/api/favorites"));
    }

    // The rule as a case table, translated to SQL for lists.
    [Fact]
    public async Task Visibility_rule_follows_the_case_table()
    {
        await using var world = await World.StartAsync(this.database);
        var (removedId, _) = await world.Library.App.AddPersonAsync("Ушедший");
        await world.Library.ExecuteAsync($"update kodex.people set removed = true where id = '{removedId}'");
        // Waiting on the list, or taken off it: hidden exactly like a removed owner.
        var (waitingId, _) = await world.Library.App.AddPersonAsync("Ждущий");
        await world.Library.ExecuteAsync($"update kodex.people set admitted = false where id = '{waitingId}'");
        var viewer = world.BId;
        var other = world.CId;
        (Id Owner, string Visibility, Id[] SharedWith, bool Expected)[] cases =
        [
            (viewer, Visibility.Private, [], true),
            (viewer, Visibility.People, [], true),
            (other, Visibility.Private, [], false),
            (other, Visibility.Organization, [], true),
            (other, Visibility.People, [viewer], true),
            (other, Visibility.People, [world.AId], false),
            (other, Visibility.People, [], false),
            (removedId, Visibility.Organization, [], false),
            (removedId, Visibility.People, [viewer], false),
            (waitingId, Visibility.Organization, [], false),
            (waitingId, Visibility.People, [viewer], false),
        ];

        await using var scope = world.Library.App.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<KodexDbContext>();
        foreach (var (owner, visibility, sharedWith, expected) in cases)
        {
            var mark = new Mark { DocumentId = Id.TryParse(world.Document, out var document) ? document : default, Page = 1, Quote = "q", OwnerId = owner, Visibility = visibility, SharedWith = sharedWith, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            database.Add(mark);
            await database.SaveChangesAsync(Ct);
            Assert.True(expected == await database.Set<Mark>().Where(m => m.Id == mark.Id).VisibleTo(database, viewer, null).AnyAsync(Ct), $"database: {owner} {visibility}");
        }
    }

    private static async Task<JsonArray> ListAsync(HttpClient client, string path) => (await ReadAsync(client, path)).AsArray();

    private static async Task<JsonNode> ReadAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode} {body}");
        return JsonNode.Parse(body)!;
    }

    private static async Task ExpectAsync(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {body}");
            if (code is not null)
            {
                Assert.Contains($"\"{code}\"", body);
            }
        }
    }

    /// <summary>A two-page document and three signed-in people: A, B and C.</summary>
    private sealed class World : IAsyncDisposable
    {
        private World(LibraryApp library)
        {
            this.Library = library;
        }

        public LibraryApp Library { get; }

        public string Document { get; private set; } = "";

        public Id AId { get; private set; }

        public Id BId { get; private set; }

        public Id CId { get; private set; }

        public HttpClient A { get; private set; } = null!;

        public HttpClient B { get; private set; } = null!;

        public HttpClient C { get; private set; } = null!;

        public static async Task<World> StartAsync(KodexDatabase database)
        {
            var library = await LibraryApp.StartAsync(database, anonymousRead: false);
            var sha = library.Folder.Add(LibraryFolder.Sp, 10, 1, "СП РК 77.61-1-2077", "Бетонные конструкции", "marks.pdf", LibraryFolder.Pdf($"First {Guid.NewGuid()} body text", $"Second {Guid.NewGuid()} body text"));
            library.Folder.Seal();
            await library.ScanAsync();
            var world = new World(library) { Document = await library.IdOf(sha) };
            string a, b, c;
            (world.AId, a) = await library.App.AddPersonAsync("Айгуль");
            (world.BId, b) = await library.App.AddPersonAsync("Бауыржан");
            (world.CId, c) = await library.App.AddPersonAsync("Сауле");
            world.A = library.App.Client(a);
            world.B = library.App.Client(b);
            world.C = library.App.Client(c);
            return world;
        }

        public async Task<string> MarkAsync(HttpClient client, object body)
        {
            using var response = await client.PostAsJsonAsync("/api/marks", body, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {text}");
            return JsonNode.Parse(text)!["id"]!.GetValue<string>();
        }

        public async ValueTask DisposeAsync()
        {
            this.A.Dispose();
            this.B.Dispose();
            this.C.Dispose();
            await this.Library.DisposeAsync();
        }
    }
}

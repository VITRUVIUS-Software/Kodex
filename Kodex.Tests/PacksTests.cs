using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Kodex.Packs;
using Kodex.Platform;
using Kodex.Tests.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kodex.Tests;

// Scans: shares the index with the other library tests.
[Collection(nameof(LibraryApp))]
public sealed class PacksTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly KodexDatabase database;

    public PacksTests(KodexDatabase database)
    {
        this.database = database;
    }

    [Fact]
    public async Task Everyone_pack_is_listed_for_every_person_and_anonymous_reader()
    {
        await using var world = await World.StartAsync(this.database, anonymousRead: true);
        var pack = await world.PackAsync(world.Admin, new { name = "  Бетон  ", visibility = "everyone", sharedWith = new[] { world.BId } });
        await ExpectAsync(await world.Admin.PutAsync($"/api/packs/{pack}/documents/{world.First}", null, Ct), HttpStatusCode.NoContent);
        await world.PackAsync(world.A, new { name = "Мой" });

        using var anonymous = world.Library.App.CreateClient();
        foreach (var client in new[] { world.A, world.B, anonymous })
        {
            var everyone = Assert.Single(await ListAsync(client), p => p!["visibility"]!.GetValue<string>() == "everyone");
            Assert.Equal(pack, everyone!["id"]!.GetValue<string>());
            Assert.Equal("Бетон", everyone["name"]!.GetValue<string>());
            Assert.Null(everyone["owner"]);
            Assert.False(everyone["mine"]!.GetValue<bool>());
            var document = Assert.Single(everyone["documents"]!.AsArray());
            Assert.Equal(world.First, document!["id"]!.GetValue<string>());
            Assert.Equal("СП РК 77.71-1-2077", document["designation"]!.GetValue<string>());
            Assert.Equal("Бетонные конструкции", document["title"]!.GetValue<string>());
            Assert.Equal("Свод правил Республики Казахстан (СП РК)", document["section"]!.GetValue<string>());
            Assert.Equal("indexed", document["status"]!.GetValue<string>());
        }
        // A's own pack is A's: listed with its owner for A, not for an anonymous reader.
        var mine = Assert.Single(await ListAsync(world.A), p => p!["visibility"]!.GetValue<string>() == "private");
        Assert.True(mine!["mine"]!.GetValue<bool>());
        Assert.Equal(world.AId.ToString(), mine["owner"]!["id"]!.GetValue<string>());
        Assert.Equal("Айгуль", mine["owner"]!["name"]!.GetValue<string>());
        Assert.Single(await ListAsync(anonymous));
    }

    [Fact]
    public async Task Only_an_admin_makes_an_everyone_pack()
    {
        await using var world = await World.StartAsync(this.database, anonymousRead: false);
        await ExpectAsync(await world.A.PostAsJsonAsync("/api/packs", new { name = "Для всех", visibility = "everyone" }, Ct), HttpStatusCode.Forbidden, "not-owner");

        var pack = await world.PackAsync(world.Admin, new { name = "Для всех", visibility = "everyone" });
        // Seen by A, changed only by administrators.
        await ExpectAsync(await world.A.PatchAsJsonAsync($"/api/packs/{pack}", new { name = "Моё" }, Ct), HttpStatusCode.Forbidden, "not-owner");
        await ExpectAsync(await world.A.PutAsync($"/api/packs/{pack}/documents/{world.First}", null, Ct), HttpStatusCode.Forbidden, "not-owner");
        await ExpectAsync(await world.A.DeleteAsync($"/api/packs/{pack}", Ct), HttpStatusCode.Forbidden, "not-owner");
        // Does not cross over to a personal pack, nor a personal one to everyone.
        await ExpectAsync(await world.Admin.PatchAsJsonAsync($"/api/packs/{pack}", new { visibility = "organization" }, Ct), HttpStatusCode.BadRequest, "pack-invalid");
        var own = await world.PackAsync(world.Admin, new { name = "Своё" });
        await ExpectAsync(await world.Admin.PatchAsJsonAsync($"/api/packs/{own}", new { visibility = "everyone" }, Ct), HttpStatusCode.BadRequest, "pack-invalid");

        await ExpectAsync(await world.Admin.PatchAsJsonAsync($"/api/packs/{pack}", new { name = "Общий" }, Ct), HttpStatusCode.NoContent);
        // An administrator manages packs «для всех» only, not people's own.
        var shared = await world.PackAsync(world.A, new { name = "Общий А", visibility = "organization" });
        var hidden = await world.PackAsync(world.A, new { name = "Личный А" });
        await ExpectAsync(await world.Admin.DeleteAsync($"/api/packs/{shared}", Ct), HttpStatusCode.Forbidden, "not-owner");
        await ExpectAsync(await world.Admin.DeleteAsync($"/api/packs/{hidden}", Ct), HttpStatusCode.NotFound, "not-found");
        await ExpectAsync(await world.A.DeleteAsync($"/api/packs/{shared}", Ct), HttpStatusCode.NoContent);
        Assert.Equal("Общий", Assert.Single(await ListAsync(world.B))!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Shared_pack_lists_its_documents_for_the_listed_person()
    {
        await using var world = await World.StartAsync(this.database, anonymousRead: false);
        var pack = await world.PackAsync(world.A, new { name = "Арматура", visibility = "people", sharedWith = new[] { world.BId } });
        await ExpectAsync(await world.A.PutAsync($"/api/packs/{pack}/documents/{world.First}", null, Ct), HttpStatusCode.NoContent);
        // Twice is the same as once.
        await ExpectAsync(await world.A.PutAsync($"/api/packs/{pack}/documents/{world.First}", null, Ct), HttpStatusCode.NoContent);
        await ExpectAsync(await world.A.PutAsync($"/api/packs/{pack}/documents/{world.Second}", null, Ct), HttpStatusCode.NoContent);
        await ExpectAsync(await world.A.PutAsync($"/api/packs/{pack}/documents/{Guid.NewGuid()}", null, Ct), HttpStatusCode.NotFound, "not-found");

        var shared = Assert.Single(await ListAsync(world.B));
        Assert.Equal(pack, shared!["id"]!.GetValue<string>());
        Assert.False(shared["mine"]!.GetValue<bool>());
        // Who it is shared with is the owner's to see, not the listed people's.
        Assert.Empty(shared["sharedWith"]!.AsArray());
        var listed = Assert.Single(Assert.Single(await ListAsync(world.A))!["sharedWith"]!.AsArray());
        Assert.Equal(world.BId.ToString(), listed!["id"]!.GetValue<string>());
        Assert.Equal("Бауыржан", listed["name"]!.GetValue<string>());
        Assert.Equal(2, shared["documents"]!.AsArray().Count);
        Assert.Empty(await ListAsync(world.C));
        // B only reads it; C does not know it exists.
        await ExpectAsync(await world.B.PutAsync($"/api/packs/{pack}/documents/{world.First}", null, Ct), HttpStatusCode.Forbidden, "not-owner");
        await ExpectAsync(await world.B.DeleteAsync($"/api/packs/{pack}/documents/{world.First}", Ct), HttpStatusCode.Forbidden, "not-owner");
        await ExpectAsync(await world.C.PatchAsJsonAsync($"/api/packs/{pack}", new { name = "Чужое" }, Ct), HttpStatusCode.NotFound, "not-found");

        // A document gone from the library stays in the pack as missing, and cannot be added again.
        await world.Library.ExecuteAsync($"update kodex.documents set status = 'missing' where id = '{world.First}'");
        var documents = Assert.Single(await ListAsync(world.B))!["documents"]!.AsArray();
        Assert.Equal("missing", Assert.Single(documents, d => d!["id"]!.GetValue<string>() == world.First)!["status"]!.GetValue<string>());
        await ExpectAsync(await world.A.PutAsync($"/api/packs/{pack}/documents/{world.First}", null, Ct), HttpStatusCode.NotFound, "not-found");

        await ExpectAsync(await world.A.DeleteAsync($"/api/packs/{pack}/documents/{world.Second}", Ct), HttpStatusCode.NoContent);
        Assert.Single(Assert.Single(await ListAsync(world.B))!["documents"]!.AsArray());

        // Deleted with its documents.
        await ExpectAsync(await world.A.DeleteAsync($"/api/packs/{pack}", Ct), HttpStatusCode.NoContent);
        Assert.Empty(await ListAsync(world.B));
        Assert.Equal(0, await this.database.QueryAsync<int>($"select count(*)::int from kodex.pack_documents where pack_id = '{pack}'"));
    }

    [Fact]
    public async Task Search_by_pack_returns_only_its_documents()
    {
        await using var world = await World.StartAsync(this.database, anonymousRead: false);
        var pack = await world.PackAsync(world.A, new { name = "Только первый" });
        await ExpectAsync(await world.A.PutAsync($"/api/packs/{pack}/documents/{world.First}", null, Ct), HttpStatusCode.NoContent);

        // Both documents carry the word and the designation prefix; the pack narrows both kinds of search.
        Assert.Equal(2, (await SearchAsync(world.A, world.Word)).Count);
        foreach (var query in new[] { world.Word, "СП РК 77.7" })
        {
            var hits = await SearchAsync(world.A, query, pack);
            Assert.NotEmpty(hits);
            Assert.All(hits, hit => Assert.Equal(world.First, hit!["documentId"]!.GetValue<string>()));
        }
    }

    [Fact]
    public async Task Search_by_someone_elses_private_pack_is_not_found()
    {
        await using var world = await World.StartAsync(this.database, anonymousRead: true);
        var pack = await world.PackAsync(world.A, new { name = "Личный" });
        await ExpectAsync(await world.A.PutAsync($"/api/packs/{pack}/documents/{world.First}", null, Ct), HttpStatusCode.NoContent);

        using var anonymous = world.Library.App.CreateClient();
        foreach (var client in new[] { world.B, anonymous })
        {
            await ExpectAsync(await client.GetAsync($"/api/norms/search?q={Uri.EscapeDataString(world.Word)}&pack={pack}", Ct), HttpStatusCode.NotFound, "not-found");
        }
        await ExpectAsync(await world.A.GetAsync($"/api/norms/search?q={Uri.EscapeDataString(world.Word)}&pack={Guid.NewGuid()}", Ct), HttpStatusCode.NotFound, "not-found");
        // A pack «для всех» narrows an anonymous search.
        var everyone = await world.PackAsync(world.Admin, new { name = "Для всех", visibility = "everyone" });
        await ExpectAsync(await world.Admin.PutAsync($"/api/packs/{everyone}/documents/{world.Second}", null, Ct), HttpStatusCode.NoContent);
        var hit = Assert.Single(await SearchAsync(anonymous, world.Word, everyone));
        Assert.Equal(world.Second, hit!["documentId"]!.GetValue<string>());
        await ExpectAsync(await world.A.GetAsync($"/api/norms/search?q={Uri.EscapeDataString(world.Word)}&pack=not-an-id", Ct), HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task Sections_by_pack_count_only_its_documents()
    {
        await using var world = await World.StartAsync(this.database, anonymousRead: true);
        var pack = await world.PackAsync(world.A, new { name = "Только первый" });
        await ExpectAsync(await world.A.PutAsync($"/api/packs/{pack}/documents/{world.First}", null, Ct), HttpStatusCode.NoContent);

        Assert.Equal(2, Assert.Single((await ReadAsync(world.A, "/api/norms/sections")).AsArray())!["count"]!.GetValue<int>());
        Assert.Equal(1, Assert.Single((await ReadAsync(world.A, $"/api/norms/sections?pack={pack}")).AsArray())!["count"]!.GetValue<int>());
        // Someone else's private pack is not found, as in search.
        using var anonymous = world.Library.App.CreateClient();
        foreach (var client in new[] { world.B, anonymous })
        {
            await ExpectAsync(await client.GetAsync($"/api/norms/sections?pack={pack}", Ct), HttpStatusCode.NotFound, "not-found");
        }
    }

    [Fact]
    public async Task Pack_of_an_owner_not_admitted_is_hidden()
    {
        await using var world = await World.StartAsync(this.database, anonymousRead: false);
        await world.PackAsync(world.A, new { name = "Общий", visibility = "organization" });
        Assert.Single(await ListAsync(world.B));

        await world.Library.ExecuteAsync($"update kodex.people set admitted = false where id = '{world.AId}'");

        Assert.Empty(await ListAsync(world.B));
    }

    [Fact]
    public async Task Pack_name_and_list_are_checked()
    {
        await using var world = await World.StartAsync(this.database, anonymousRead: false);
        object[] invalid =
        [
            new { name = "" },
            new { name = "   " },
            new { name = new string('x', 121) },
            new { name = "x", visibility = "unknown" },
            new { name = "x", visibility = "people", sharedWith = new[] { Guid.NewGuid() } },
        ];
        foreach (var body in invalid)
        {
            await ExpectAsync(await world.A.PostAsJsonAsync("/api/packs", body, Ct), HttpStatusCode.BadRequest, "pack-invalid");
        }
        var pack = await world.PackAsync(world.A, new { name = new string('x', 120), visibility = "organization", sharedWith = new[] { world.BId } });
        // sharedWith means nothing outside "people", so it is not kept.
        Assert.Equal(0, await this.database.QueryAsync<int>($"select cardinality(shared_with) from kodex.packs where id = '{pack}'"));
        await ExpectAsync(await world.A.PatchAsJsonAsync($"/api/packs/{pack}", new { name = " " }, Ct), HttpStatusCode.BadRequest, "pack-invalid");
        await ExpectAsync(await world.A.PatchAsJsonAsync($"/api/packs/{Guid.NewGuid()}", new { name = "x" }, Ct), HttpStatusCode.NotFound, "not-found");
    }

    // The same cases for both forms of the rule, as for marks: in memory, and translated to SQL.
    [Fact]
    public async Task Visibility_rule_for_packs_is_the_same_in_memory_and_in_the_database()
    {
        await using var world = await World.StartAsync(this.database, anonymousRead: false);
        var viewer = world.BId;
        var (removedId, _) = await world.Library.App.AddPersonAsync("Ушедший");
        var (waitingId, _) = await world.Library.App.AddPersonAsync("Ждущий");
        await world.Library.ExecuteAsync($"update kodex.people set removed = true where id = '{removedId}'; update kodex.people set admitted = false where id = '{waitingId}'");
        (Id? Viewer, Id? Owner, string Visibility, Id[] SharedWith, bool Expected)[] cases =
        [
            (viewer, null, Visibility.Everyone, [], true),
            (null, null, Visibility.Everyone, [], true),
            (null, world.AId, Visibility.Organization, [], false),
            (null, world.AId, Visibility.Private, [], false),
            (viewer, world.AId, Visibility.Organization, [], true),
            (viewer, world.AId, Visibility.Private, [], false),
            (viewer, world.AId, Visibility.People, [viewer], true),
            (viewer, viewer, Visibility.Private, [], true),
            (viewer, removedId, Visibility.Organization, [], false),
            (viewer, waitingId, Visibility.People, [viewer], false),
        ];

        await using var scope = world.Library.App.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<KodexDbContext>();
        foreach (var (who, owner, visibility, sharedWith, expected) in cases)
        {
            var pack = new Pack { Name = "p", OwnerId = owner, Visibility = visibility, SharedWith = sharedWith, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            database.Add(pack);
            await database.SaveChangesAsync(Ct);
            Assert.True(expected == Visibility.CanSee(who, owner, owner == removedId || owner == waitingId, visibility, sharedWith), $"memory: {who} {owner} {visibility}");
            Assert.True(expected == await database.Set<Pack>().Where(p => p.Id == pack.Id).VisibleTo(database, who).AnyAsync(Ct), $"database: {who} {owner} {visibility}");
        }
    }

    private static async Task<JsonArray> ListAsync(HttpClient client) => (await ReadAsync(client, "/api/packs")).AsArray();

    private static async Task<JsonArray> SearchAsync(HttpClient client, string query, string? pack = null) =>
        (await ReadAsync(client, $"/api/norms/search?q={Uri.EscapeDataString(query)}" + (pack is null ? "" : $"&pack={pack}"))).AsArray();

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

    /// <summary>Two documents sharing a rare word, an administrator and three people: A, B and C.</summary>
    private sealed class World : IAsyncDisposable
    {
        private World(LibraryApp library)
        {
            this.Library = library;
        }

        public LibraryApp Library { get; }

        public string Word { get; } = "щебень" + string.Concat(Guid.NewGuid().ToString("N")[..6].Select(c => "абвгдежзик"[char.IsDigit(c) ? c - '0' : c - 'a']));

        public string First { get; private set; } = "";

        public string Second { get; private set; } = "";

        public Id AId { get; private set; }

        public Id BId { get; private set; }

        public HttpClient Admin { get; private set; } = null!;

        public HttpClient A { get; private set; } = null!;

        public HttpClient B { get; private set; } = null!;

        public HttpClient C { get; private set; } = null!;

        public static async Task<World> StartAsync(KodexDatabase database, bool anonymousRead)
        {
            var library = await LibraryApp.StartAsync(database, anonymousRead);
            var world = new World(library);
            var first = library.Folder.Add(LibraryFolder.Sp, 10, 71, "СП РК 77.71-1-2077", "Бетонные конструкции", "packs1.docx", LibraryFolder.Docx([$"Первый {world.Word} {Guid.NewGuid()}"]));
            var second = library.Folder.Add(LibraryFolder.Sp, 10, 72, "СП РК 77.72-1-2077", "Каменные конструкции", "packs2.docx", LibraryFolder.Docx([$"Второй {world.Word} {Guid.NewGuid()}"]));
            library.Folder.Seal();
            Assert.Null((await library.ScanAsync()).Error);
            world.First = await library.IdOf(first);
            world.Second = await library.IdOf(second);
            string admin, a, b, c;
            (_, admin) = await library.App.AddPersonAsync("Администратор", admin: true);
            (world.AId, a) = await library.App.AddPersonAsync("Айгуль");
            (world.BId, b) = await library.App.AddPersonAsync("Бауыржан");
            (_, c) = await library.App.AddPersonAsync("Сауле");
            world.Admin = library.App.Client(admin);
            world.A = library.App.Client(a);
            world.B = library.App.Client(b);
            world.C = library.App.Client(c);
            return world;
        }

        public async Task<string> PackAsync(HttpClient client, object body)
        {
            using var response = await client.PostAsJsonAsync("/api/packs", body, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {text}");
            return JsonNode.Parse(text)!["id"]!.GetValue<string>();
        }

        public async ValueTask DisposeAsync()
        {
            this.Admin.Dispose();
            this.A.Dispose();
            this.B.Dispose();
            this.C.Dispose();
            await this.Library.DisposeAsync();
        }
    }
}

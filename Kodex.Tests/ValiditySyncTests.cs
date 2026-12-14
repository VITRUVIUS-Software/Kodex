using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Kodex.Library;
using Kodex.Tests.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Kodex.Tests;

/// <summary>Statuses taken from another Kodex (Kodex VITRUVIUS): what it gives away, and how they are set here.</summary>
[Collection(nameof(LibraryApp))]
public sealed class ValiditySyncTests(KodexDatabase database)
{
    private const string SourceUrl = "http://vitruvius.test/";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Source source = new();

    [Fact]
    public async Task Source_gives_only_manual_marks_without_paths_and_without_signing_in()
    {
        await using var library = await LibraryApp.StartAsync(database, anonymousRead: false, settings: Publish());
        var replaced = library.Folder.Add(LibraryFolder.Sp, 10, 91, "СП РК 77.91-1-2077", "Заменён", "a.docx", LibraryFolder.Docx([$"А {Guid.NewGuid()}"]));
        var withdrawn = library.Folder.Add(LibraryFolder.Sp, 10, 92, "СП РК 77.92-1-2077", "Отменён", "b.docx", LibraryFolder.Docx([$"Б {Guid.NewGuid()}"]));
        library.Folder.Add(LibraryFolder.Sp, 10, 93, "СП РК 77.93-1-2077", "Действует", "c.docx", LibraryFolder.Docx([$"В {Guid.NewGuid()}"]));
        var synced = library.Folder.Add(LibraryFolder.Sp, 10, 94, "СП РК 77.94-1-2077", "Из источника", "d.docx", LibraryFolder.Docx([$"Г {Guid.NewGuid()}"]));
        var missing = library.Folder.Add(LibraryFolder.Sp, 10, 95, "СП РК 77.95-1-2077", "Убран", "e.docx", LibraryFolder.Docx([$"Д {Guid.NewGuid()}"]));
        library.Folder.Seal();
        await library.ScanAsync();
        var (_, adminKey) = await library.App.AddPersonAsync("Администратор", admin: true);
        using var admin = library.App.Client(adminKey);
        await PutAsync(admin, await library.IdOf(replaced), new { validity = "replaced", replacedBy = "СП РК 77.91-1-2078", note = "Приказ № 1" });
        await PutAsync(admin, await library.IdOf(withdrawn), new { validity = "withdrawn" });
        await PutAsync(admin, await library.IdOf(missing), new { validity = "withdrawn" });
        await library.ExecuteAsync($"update kodex.documents set validity = 'withdrawn', validity_synced = true where sha256 = '{synced}'");
        await library.ExecuteAsync($"update kodex.documents set status = 'missing' where sha256 = '{missing}'");

        using var response = await library.GetAsync("/api/validity");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var listed = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["documents"]!.AsArray();
        Assert.Equal(["СП РК 77.91-1-2077", "СП РК 77.92-1-2077"], listed.Select(d => (string)d!["designation"]!).Order());
        var first = listed.Single(d => (string)d!["validity"]! == "replaced")!.AsObject();
        Assert.Equal(["designation", "designationKey", "note", "replacedBy", "setAt", "validity"], first.Select(p => p.Key).Order());
        Assert.Equal(Designations.Key("СП РК 77.91-1-2077"), (string)first["designationKey"]!);
        Assert.Equal("СП РК 77.91-1-2078", (string)first["replacedBy"]!);
        Assert.Equal("Приказ № 1", (string)first["note"]!);
        Assert.NotNull(first["setAt"]);
    }

    [Fact]
    public async Task Sync_sets_a_document_nobody_marked_and_finds_the_replacement_here()
    {
        await using var library = await this.StartAsync();
        var word = Word();
        var old = library.Folder.Add(LibraryFolder.Sp, 10, 91, "СП РК 77.91-1-2077", "Старая", "old.docx", LibraryFolder.Docx([$"Старая {word} {Guid.NewGuid()}"]));
        var @new = library.Folder.Add(LibraryFolder.Sp, 10, 92, "СП РК 77.91-1-2078", "Новая", "new.docx", LibraryFolder.Docx([$"Новая {word} {Guid.NewGuid()}"]));
        var twice = library.Folder.Add(LibraryFolder.Sp, 10, 93, "СП РК 77.93-1-2077", "Дважды", "twice.docx", LibraryFolder.Docx([$"Дважды {Guid.NewGuid()}"]));
        library.Folder.Seal();
        await library.ScanAsync();
        var (oldId, newId, twiceId) = (await library.IdOf(old), await library.IdOf(@new), await library.IdOf(twice));
        var setAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        // Typed differently there: matched by the key, not the spelling.
        this.source.Answer = () => Json(
            // The source's key is made by its version of the rules: ignored, the key is made here.
            Entry("CП РК 77.91-1-2077", "replaced", "СП РК 77.91-1-2078", "Приказ № 5", setAt, key: "сп-рк-77-91-1-2077-по-другим-правилам"),
            Entry("СП РК 77.93-1-2077", "replaced", "СП РК 1-2000", null, setAt),
            // An offset, as another source may send it.
            Entry("СП РК 77.93-1-2077", "withdrawn", null, "Позже", setAt.AddDays(1).ToOffset(TimeSpan.FromHours(5))));

        await this.SyncAsync(library);

        Assert.Equal(new Uri(SourceUrl + "api/validity"), this.source.Asked);
        var card = await CardAsync(library, oldId);
        Assert.Equal("replaced", (string)card["validity"]!);
        Assert.True((bool)card["validitySynced"]!);
        Assert.Equal(newId, (string)card["replacedById"]!);
        Assert.Equal("Приказ № 5", (string)card["validityNote"]!);
        Assert.Equal(setAt, (DateTimeOffset)card["validitySetAt"]!);
        var later = await CardAsync(library, twiceId);
        Assert.Equal("withdrawn", (string)later["validity"]!);
        Assert.Equal("Позже", (string)later["validityNote"]!);
        Assert.Equal(setAt.AddDays(1), (DateTimeOffset)later["validitySetAt"]!);
        Assert.False((bool)(await CardAsync(library, newId))["validitySynced"]!);

        // Everywhere the validity goes, the flag goes with it.
        Assert.True((bool)(await library.SearchAsync(word)).Single(h => (string)h!["documentId"]! == oldId)!["validitySynced"]!);
        var listed = JsonNode.Parse(await (await library.GetAsync("/api/norms/documents")).Content.ReadAsStringAsync(Ct))!.AsArray();
        Assert.True((bool)listed.Single(d => (string)d!["id"]! == oldId)!["validitySynced"]!);
        var page = JsonNode.Parse(await (await library.GetAsync($"/api/norms/documents/{oldId}/pages/1")).Content.ReadAsStringAsync(Ct))!;
        Assert.True((bool)page["validitySynced"]!);

        var sync = (await StateAsync(library))["validitySync"]!;
        Assert.Equal(SourceUrl, (string)sync["source"]!);
        Assert.Equal(2, (int)sync["applied"]!);
        Assert.Null(sync["error"]);
        Assert.NotNull(sync["checkedAt"]);

        // A second instance asking this one gets nothing back: only manual marks are given.
        var given = JsonNode.Parse(await (await library.GetAsync("/api/validity")).Content.ReadAsStringAsync(Ct))!["documents"]!.AsArray();
        Assert.Empty(given);
    }

    [Fact]
    public async Task Manual_mark_wins_before_the_sync_and_after_it()
    {
        await using var library = await this.StartAsync();
        var marked = library.Folder.Add(LibraryFolder.Sp, 10, 91, "СП РК 77.91-1-2077", "Отмечен", "a.docx", LibraryFolder.Docx([$"А {Guid.NewGuid()}"]));
        var later = library.Folder.Add(LibraryFolder.Sp, 10, 92, "СП РК 77.92-1-2077", "Позже", "b.docx", LibraryFolder.Docx([$"Б {Guid.NewGuid()}"]));
        library.Folder.Seal();
        await library.ScanAsync();
        var (markedId, laterId) = (await library.IdOf(marked), await library.IdOf(later));
        var (_, adminKey) = await library.App.AddPersonAsync("Администратор", admin: true);
        using var admin = library.App.Client(adminKey);
        await PutAsync(admin, markedId, new { validity = "withdrawn", note = "Наше" });
        this.source.Answer = () => Json(
            Entry("СП РК 77.91-1-2077", "replaced", "СП РК 1-2000", null, DateTimeOffset.UtcNow),
            Entry("СП РК 77.92-1-2077", "withdrawn", null, null, DateTimeOffset.UtcNow));

        await this.SyncAsync(library);
        var mine = await CardAsync(library, markedId);
        Assert.Equal("withdrawn", (string)mine["validity"]!);
        Assert.Equal("Наше", (string)mine["validityNote"]!);
        Assert.False((bool)mine["validitySynced"]!);
        Assert.True((bool)(await CardAsync(library, laterId))["validitySynced"]!);

        // «Действует» said here after the sync stays, though the source still says withdrawn.
        var back = await PutAsync(admin, laterId, new { validity = "in-force" });
        Assert.False((bool)back["validitySynced"]!);
        await this.SyncAsync(library);
        var kept = await CardAsync(library, laterId);
        Assert.Equal("in-force", (string)kept["validity"]!);
        Assert.False((bool)kept["validitySynced"]!);
    }

    [Fact]
    public async Task Gone_from_the_source_is_in_force_again()
    {
        await using var library = await this.StartAsync();
        var sha = library.Folder.Add(LibraryFolder.Sp, 10, 91, "СП РК 77.91-1-2077", "Ошибка источника", "a.docx", LibraryFolder.Docx([$"А {Guid.NewGuid()}"]));
        var unnamed = library.Folder.Add(LibraryFolder.Sp, 10, 92, "СП РК 77.92-1-2077", "Без обозначения потом", "b.docx", LibraryFolder.Docx([$"Б {Guid.NewGuid()}"]));
        library.Folder.Seal();
        await library.ScanAsync();
        var (id, unnamedId) = (await library.IdOf(sha), await library.IdOf(unnamed));
        var stillListed = Entry("СП РК 77.92-1-2077", "withdrawn", null, null, DateTimeOffset.UtcNow);
        this.source.Answer = () => Json(Entry("СП РК 77.91-1-2077", "replaced", "СП РК 1-2000", "Ошибочно", DateTimeOffset.UtcNow), stillListed);
        await this.SyncAsync(library);
        Assert.Equal("replaced", (string)(await CardAsync(library, id))["validity"]!);
        Assert.Equal("withdrawn", (string)(await CardAsync(library, unnamedId))["validity"]!);

        // The first is gone from the source; the second is still there, but its designation was taken away here.
        this.source.Answer = () => Json(stillListed);
        await library.ExecuteAsync($"update kodex.documents set designation = null, designation_key = null where sha256 = '{unnamed}'");
        await this.SyncAsync(library);

        var card = await CardAsync(library, id);
        Assert.Equal("in-force", (string)card["validity"]!);
        Assert.False((bool)card["validitySynced"]!);
        Assert.Null(card["replacedBy"]);
        Assert.Null(card["validityNote"]);
        var lost = await CardAsync(library, unnamedId);
        Assert.Equal("in-force", (string)lost["validity"]!);
        Assert.False((bool)lost["validitySynced"]!);
        Assert.Equal(0, (int)(await StateAsync(library))["validitySync"]!["applied"]!);
    }

    [Fact]
    public async Task Broken_source_changes_nothing_and_says_why()
    {
        await using var library = await this.StartAsync();
        var sha = library.Folder.Add(LibraryFolder.Sp, 10, 91, "СП РК 77.91-1-2077", "Одна", "a.docx", LibraryFolder.Docx([$"А {Guid.NewGuid()}"]));
        library.Folder.Seal();
        await library.ScanAsync();
        var id = await library.IdOf(sha);
        this.source.Answer = () => Json(Entry("СП РК 77.91-1-2077", "withdrawn", null, null, DateTimeOffset.UtcNow));
        await this.SyncAsync(library);

        var broken = new (Func<HttpResponseMessage> Answer, string Error)[]
        {
            (() => throw new HttpRequestException("down"), "source-unreachable"),
            (() => new HttpResponseMessage(HttpStatusCode.InternalServerError), "source-unreachable"),
            (() => Text("<html>not json</html>"), "source-invalid"),
            (() => Text("{}"), "source-invalid"),
            (() => Text("""{ "documents": [ null ] }"""), "source-invalid"),
            (() => Text("""{ "documents": [ { "designation": "СП РК 77.91-1-2077", "validity": "lost", "setAt": "2026-12-01T00:00:00Z" } ] }"""), "source-invalid"),
            (() => Text("""{ "documents": [ { "designation": "СП РК 77.91-1-2077", "validity": "replaced", "setAt": "2026-12-01T00:00:00Z" } ] }"""), "source-invalid"),
            // Only the source's key, no designation: nothing to make a key from here.
            (() => Text("""{ "documents": [ { "designationKey": "сп-рк-77.91-1-2077", "validity": "withdrawn", "setAt": "2026-12-01T00:00:00Z" } ] }"""), "source-invalid"),
            // Headers, then silence: the deadline covers the body too.
            (() => new HttpResponseMessage { Content = new StreamContent(new Silent()) }, "source-unreachable"),
            (() => Text("""{ "documents": [ """ + string.Join(",", Enumerable.Repeat("""{ "designation": "x" }""", 400_000)) + "] }"), "source-too-large"),
        };
        foreach (var (answer, error) in broken)
        {
            this.source.Answer = answer;
            await this.SyncAsync(library);

            var card = await CardAsync(library, id);
            Assert.Equal("withdrawn", (string)card["validity"]!);
            Assert.True((bool)card["validitySynced"]!);
            Assert.Equal(error, (string?)(await StateAsync(library))["validitySync"]!["error"]);
        }
    }

    [Fact]
    public async Task Statuses_are_not_given_unless_the_instance_publishes_them()
    {
        await using var library = await LibraryApp.StartAsync(database, anonymousRead: true);
        var sha = library.Folder.Add(LibraryFolder.Sp, 10, 91, "СП РК 77.91-1-2077", "Отменён", "a.docx", LibraryFolder.Docx([$"А {Guid.NewGuid()}"]));
        library.Folder.Seal();
        await library.ScanAsync();
        await library.ExecuteAsync($"update kodex.documents set validity = 'withdrawn' where sha256 = '{sha}'");

        using var response = await library.GetAsync("/api/validity");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("\"not-found\"", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Mark_saved_after_a_sync_wrote_the_row_is_wholly_the_administrators()
    {
        var sync = new SyncMeanwhile(database);
        await using var library = await LibraryApp.StartAsync(database, anonymousRead: true, services => services.ConfigureDbContext<KodexDbContext>(o => o.AddInterceptors(sync)));
        var sha = library.Folder.Add(LibraryFolder.Sp, 10, 91, "СП РК 77.91-1-2077", "Одна", "a.docx", LibraryFolder.Docx([$"А {Guid.NewGuid()}"]));
        library.Folder.Seal();
        await library.ScanAsync();
        var (_, adminKey) = await library.App.AddPersonAsync("Администратор", admin: true);
        using var admin = library.App.Client(adminKey);

        // Between the mark reading the row and saving it, the sync writes its status.
        sync.Sql = $"update kodex.documents set validity = 'withdrawn', validity_note = 'Приказ VITRUVIUS', validity_set_at = now(), validity_synced = true where sha256 = '{sha}'";
        await PutAsync(admin, await library.IdOf(sha), new { validity = "replaced", replacedBy = "СП РК 1-2000" });

        Assert.Null(sync.Sql);
        Assert.Equal("replaced - false", await database.QueryAsync<string>($"select validity || ' ' || coalesce(validity_note, '-') || ' ' || validity_synced from kodex.documents where sha256 = '{sha}'"));
    }

    [Fact]
    public async Task Without_a_source_there_is_no_sync()
    {
        await using var library = await LibraryApp.StartAsync(database, anonymousRead: true);

        await ValiditySync.RunAsync(library.App.Services, Ct);

        Assert.Null((await StateAsync(library))["validitySync"]);
        Assert.Null(library.App.Services.GetRequiredService<ValiditySyncState>().CheckedAt);
    }

    [Fact]
    public async Task One_instance_takes_the_statuses_another_gives()
    {
        await using var giver = await LibraryApp.StartAsync(database, anonymousRead: false, settings: Publish());
        var given = giver.Folder.Add(LibraryFolder.Sp, 10, 91, "СП РК 77.91-1-2077", "Там", "a.docx", LibraryFolder.Docx([$"А {Guid.NewGuid()}"]));
        giver.Folder.Seal();
        await giver.ScanAsync();
        var (_, adminKey) = await giver.App.AddPersonAsync("Администратор", admin: true);
        using (var admin = giver.App.Client(adminKey))
        {
            await PutAsync(admin, await giver.IdOf(given), new { validity = "withdrawn", note = "Приказ" });
        }

        // The taker has its own database and its own copy of the file; its requests go to the giver's test server.
        var name = "kodex_" + Guid.NewGuid().ToString("N");
        // Alone: create database refuses to run in the implicit transaction of a batch.
        await database.QueryAsync<object?>($"create database {name}");
        var connection = new NpgsqlConnectionStringBuilder(database.ConnectionString) { Database = name }.ConnectionString;
        await Database.MigrateAsync(connection, Ct);
        using var folder = new LibraryFolder();
        var taken = folder.Add(LibraryFolder.Sp, 10, 91, "СП РК 77.91-1-2077", "Здесь", "a.docx", LibraryFolder.Docx([$"Б {Guid.NewGuid()}"]));
        folder.Seal();
        await using var taker = database.App(
            services =>
            {
                services.AddHttpClient(ValiditySync.HttpClient).ConfigurePrimaryHttpMessageHandler(() => giver.App.Server.CreateHandler());
                WithoutTimer(services);
            },
            new() { ["ConnectionStrings:Kodex"] = connection, ["Kodex:Library"] = folder.Path, ["Kodex:ValiditySource"] = "http://localhost" });
        await using (var scope = taker.Services.CreateAsyncScope())
        {
            var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();
            scanner.CanRecognize = () => false;
            await scanner.RunAsync(Ct);
        }

        await ValiditySync.RunAsync(taker.Services, Ct);

        Assert.Null(taker.Services.GetRequiredService<ValiditySyncState>().Error);
        await using var check = new NpgsqlConnection(connection);
        await check.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"select validity || ' ' || validity_note || ' ' || validity_synced from kodex.documents where sha256 = '{taken}'", check);
        Assert.Equal("withdrawn Приказ true", (string?)await command.ExecuteScalarAsync(Ct));
    }

    private async Task<LibraryApp> StartAsync() =>
        await LibraryApp.StartAsync(
            database,
            anonymousRead: true,
            services =>
            {
                // A short deadline, for the source that goes silent.
                services.AddHttpClient(ValiditySync.HttpClient, client => client.Timeout = TimeSpan.FromSeconds(1)).ConfigurePrimaryHttpMessageHandler(() => this.source);
                WithoutTimer(services);
            },
            new(Publish()) { ["Kodex:ValiditySource"] = SourceUrl });

    private static Dictionary<string, string?> Publish() => new() { ["Kodex:ValidityPublish"] = "true" };

    // The test syncs when it means to: a sync at start would race it.
    private static void WithoutTimer(IServiceCollection services) =>
        services.Remove(services.Single(s => s.ServiceType == typeof(IHostedService) && s.ImplementationType == typeof(ValiditySync)));

    private Task SyncAsync(LibraryApp library) => ValiditySync.RunAsync(library.App.Services, Ct);

    private static object Entry(string designation, string validity, string? replacedBy, string? note, DateTimeOffset setAt, string? key = null) =>
        new { designation, designationKey = key ?? Designations.Key(designation), validity, replacedBy, note, setAt };

    private static HttpResponseMessage Json(params object[] documents) => new() { Content = JsonContent.Create(new { documents }) };

    private static HttpResponseMessage Text(string body) => new() { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Word() =>
        "щебень" + string.Concat(Guid.NewGuid().ToString("N")[..6].Select(c => "абвгдежзик"[char.IsDigit(c) ? c - '0' : c - 'a']));

    private static async Task<JsonNode> CardAsync(LibraryApp library, string id) =>
        JsonNode.Parse(await (await library.GetAsync($"/api/norms/documents/{id}")).Content.ReadAsStringAsync(Ct))!;

    private static async Task<JsonNode> StateAsync(LibraryApp library)
    {
        var (_, key) = await library.App.AddPersonAsync("Смотритель", admin: true);
        using var admin = library.App.Client(key);
        return (await admin.GetFromJsonAsync<JsonNode>("/api/admin/state", Ct))!;
    }

    private static async Task<JsonNode> PutAsync(HttpClient client, string id, object body)
    {
        using var response = await client.PutAsJsonAsync($"/api/norms/documents/{id}/validity", body, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }

    /// <summary>A body that never comes: the connection went silent after the headers.</summary>
    private sealed class Silent : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Runs <see cref="Sql"/> once, on its own connection, just before a document is saved: a sync committing in between.</summary>
    private sealed class SyncMeanwhile(KodexDatabase database) : SaveChangesInterceptor
    {
        public string? Sql { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (this.Sql is { } sql && eventData.Context!.ChangeTracker.Entries<Document>().Any(e => e.State == EntityState.Modified))
            {
                this.Sql = null;
                await database.QueryAsync<int>(sql + "; select 0");
            }
            return result;
        }
    }

    /// <summary>Kodex VITRUVIUS, as far as the sync sees it: one answer to whatever is asked.</summary>
    private sealed class Source : HttpMessageHandler
    {
        public Func<HttpResponseMessage> Answer { get; set; } = () => Json();

        public Uri? Asked { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.Asked = request.RequestUri;
            return Task.FromResult(this.Answer());
        }
    }
}

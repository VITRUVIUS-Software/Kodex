using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Kodex.Library;
using Kodex.Tests.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Kodex.Tests;

/// <summary>Search by words and by meaning, with <see cref="Meaning"/> for the model.</summary>
[Collection(nameof(LibraryApp))]
public sealed class MeaningSearchTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly KodexDatabase database;
    private LibraryApp library = null!;

    public MeaningSearchTests(KodexDatabase database)
    {
        this.database = database;
    }

    public async ValueTask InitializeAsync()
    {
        this.library = await LibraryApp.StartAsync(this.database, anonymousRead: true, services => services.AddSingleton(Meaning.Embeddings()));
    }

    public ValueTask DisposeAsync() => this.library.DisposeAsync();

    private LibraryFolder Folder => this.library.Folder;

    [Fact]
    public async Task A_page_is_found_by_meaning_without_a_word_in_common()
    {
        var wanted = this.Folder.Add(LibraryFolder.Sp, 10, 1, "СП РК 79.01-1-2077", "Бетоны", "001.docx", LibraryFolder.Docx(["Кубы хранят в камере нормального твердения"]));
        this.Folder.Add(LibraryFolder.Sp, 10, 2, "СП РК 79.02-1-2077", "Кровли", "002.docx", LibraryFolder.Docx(["Уклон кровли из рулонных материалов"]));
        await this.ScanAsync();

        var hits = await this.library.SearchAsync("выдерживать образцы");

        Assert.Equal(await this.library.IdOf(wanted), hits[0]!["documentId"]!.GetValue<string>());
        Assert.Equal(1, hits[0]!["page"]!.GetValue<int>());
        // No highlight: the words did not find it. The snippet is the passage itself.
        Assert.Equal("Кубы хранят в камере нормального твердения", hits[0]!["snippet"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_page_found_both_ways_ranks_above_one_found_by_meaning_alone()
    {
        // The second is nearest in meaning (the same two meanings, no word of the query); the first has the words.
        var both = this.Folder.Add(LibraryFolder.Sp, 10, 11, "СП РК 79.11-1-2077", "Первый", "011.docx", LibraryFolder.Docx(["прочность бетона выдерживать"]));
        var meaning = this.Folder.Add(LibraryFolder.Sp, 10, 12, "СП РК 79.12-1-2077", "Второй", "012.docx", LibraryFolder.Docx(["крепость сберегают"]));
        await this.ScanAsync();

        var hits = await this.library.SearchAsync("прочность выдерживать");

        Assert.Equal([await this.library.IdOf(both), await this.library.IdOf(meaning)], hits.Select(h => h!["documentId"]!.GetValue<string>()));
        Assert.Contains("", hits[0]!["snippet"]!.GetValue<string>());
        Assert.Equal("крепость сберегают", hits[1]!["snippet"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_designation_still_comes_first()
    {
        var wanted = this.Folder.Add(LibraryFolder.Sp, 10, 21, "СП РК 79.21-1-2077", "Нужный", "021.docx", LibraryFolder.Docx(["Совсем другой текст"]));
        this.Folder.Add(LibraryFolder.Sp, 10, 22, "СП РК 80.22-1-2077", "Другой", "022.docx", LibraryFolder.Docx(["СП РК 79.21 2077"]));
        await this.ScanAsync();

        var hits = await this.library.SearchAsync("СП РК 79.21-1-2077");

        Assert.Equal(await this.library.IdOf(wanted), hits[0]!["documentId"]!.GetValue<string>());
        Assert.Equal("Нужный", hits[0]!["snippet"]!.GetValue<string>());
    }

    [Fact]
    public async Task Filters_narrow_the_meaning_hits_too()
    {
        var concrete = this.Folder.Add(LibraryFolder.Sp, 10, 31, "СП РК 79.31-1-2077", "Первый", "031.docx", LibraryFolder.Docx(["Кубы хранят в камере"]));
        this.Folder.AddUnlisted(Path.Combine("Арматура", "СП РК 79.32-1-2077 Второй.docx"), LibraryFolder.Docx(["Кубы хранят на складе"]));
        await this.ScanAsync();
        var first = await this.library.IdOf(concrete);
        var (_, key) = await this.library.App.AddPersonAsync("Админ подборок", admin: true);
        using var admin = this.library.App.Client(key);
        using var created = await admin.PostAsJsonAsync("/api/packs", new { name = "Бетон", visibility = "everyone" }, Ct);
        var pack = JsonNode.Parse(await created.Content.ReadAsStringAsync(Ct))!["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/packs/{pack}/documents/{first}", null, Ct)).StatusCode);
        const string query = "выдерживать образцы";

        Assert.Equal(2, (await this.library.SearchAsync(query)).Count);
        Assert.Equal("Арматура", Assert.Single(await this.ReadAsync($"/api/norms/search?q={Uri.EscapeDataString(query)}&section={Uri.EscapeDataString("Арматура")}"))!["section"]!.GetValue<string>());
        Assert.Equal(first, Assert.Single(await this.ReadAsync($"/api/norms/search?q={Uri.EscapeDataString(query)}&document={first}"))!["documentId"]!.GetValue<string>());
        Assert.Equal(first, Assert.Single(await this.ReadAsync($"/api/norms/search?q={Uri.EscapeDataString(query)}&pack={pack}"))!["documentId"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_missing_document_is_not_found_by_meaning()
    {
        this.Folder.Add(LibraryFolder.Sp, 10, 41, "СП РК 79.41-1-2077", "Первый", "041.docx", LibraryFolder.Docx(["Кубы хранят в камере"]));
        var gone = this.Folder.Add(LibraryFolder.Sp, 10, 42, "СП РК 79.42-1-2077", "Второй", "042.docx", LibraryFolder.Docx(["Кубы хранят на складе"]));
        await this.ScanAsync();
        var goneId = await this.library.IdOf(gone);

        File.Delete(Path.Combine(this.Folder.Path, LibraryFolder.Sp, "042.docx"));
        Assert.Equal(1, (await this.library.ScanAsync()).Missing);

        Assert.DoesNotContain(await this.library.SearchAsync("выдерживать образцы"), h => h!["documentId"]!.GetValue<string>() == goneId);
    }

    [Fact]
    public async Task State_counts_the_embedded_documents()
    {
        this.Folder.Add(LibraryFolder.Sp, 10, 51, "СП РК 79.51-1-2077", "Первый", "051.docx", LibraryFolder.Docx(["Кубы хранят в камере"]));
        this.Folder.Add(LibraryFolder.Sp, 10, 52, "СП РК 79.52-1-2077", "Второй", "052.docx", LibraryFolder.Docx(["Уклон кровли"]));
        await this.ScanAsync();
        await this.library.ExecuteAsync($"update kodex.documents set embedding_model = 'multilingual-e5-tiny' where title = 'Второй'");
        var (_, key) = await this.library.App.AddPersonAsync("Админ состояния", admin: true);
        using var admin = this.library.App.Client(key);

        var state = JsonNode.Parse(await admin.GetStringAsync("/api/admin/state", Ct))!;

        Assert.Equal(1, state["counts"]!["embedded"]!.GetValue<int>());
        Assert.Equal(2, state["counts"]!["indexed"]!.GetValue<int>());
        Assert.False(state["scan"]!["embedding"]!.GetValue<bool>());
    }

    private async Task<JsonArray> ReadAsync(string path)
    {
        using var response = await this.library.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode} {body}");
        return JsonNode.Parse(body)!.AsArray();
    }

    private async Task ScanAsync()
    {
        this.Folder.Seal();
        Assert.Null((await this.library.ScanAsync()).Error);
    }
}

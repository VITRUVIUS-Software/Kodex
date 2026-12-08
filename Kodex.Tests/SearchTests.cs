using System.Net;
using Kodex.Tests.Testing;

namespace Kodex.Tests;

[Collection(nameof(LibraryApp))]
public sealed class SearchTests : IAsyncLifetime
{
    private readonly KodexDatabase database;
    private LibraryApp library = null!;

    public SearchTests(KodexDatabase database)
    {
        this.database = database;
    }

    public async ValueTask InitializeAsync()
    {
        this.library = await LibraryApp.StartAsync(this.database, anonymousRead: true);
    }

    public ValueTask DisposeAsync() => this.library.DisposeAsync();

    private LibraryFolder Folder => this.library.Folder;

    [Fact]
    public async Task Designation_query_finds_the_document_first_despite_latin_c_and_spaces()
    {
        // The catalogue spells it with a Latin C; a body page of another norm mentions the number too.
        var wanted = this.Folder.Add(LibraryFolder.Sp, 10, 1, "CП РК 77.01-101-2077", "Пожарная безопасность зданий", "001.pdf", LibraryFolder.Pdf($"Fire {Guid.NewGuid()} text"));
        this.Folder.Add(LibraryFolder.Sp, 10, 2, "СП РК 77.01-102-2077", "Другой документ", "002.docx", LibraryFolder.Docx([$"См. 77.01-101-2077 и далее {Guid.NewGuid()}"]));
        await this.ScanAsync();

        var hits = await this.library.SearchAsync("СП РК 77.01 - 101-2077");

        Assert.Equal(await this.library.IdOf(wanted), hits[0]!["documentId"]!.GetValue<string>());
        Assert.Equal("CП РК 77.01-101-2077", hits[0]!["designation"]!.GetValue<string>());
        Assert.Equal(1, hits[0]!["page"]!.GetValue<int>());
    }

    [Fact]
    public async Task Text_query_ranks_title_over_body_and_returns_a_snippet()
    {
        var word = Word("лютикопад");
        var inBody = this.Folder.Add(LibraryFolder.Sp, 10, 3, "СП РК 77.03-1-2077", "Первый", "003.docx", LibraryFolder.Docx([$"Обычный текст про {word} в теле документа и многое другое {Guid.NewGuid()}"]));
        var inTitle = this.Folder.Add(LibraryFolder.Sp, 10, 4, "СП РК 77.04-1-2077", $"Нормы {word}", "004.docx", LibraryFolder.Docx([$"Совсем другой текст без искомого слова {Guid.NewGuid()}"]));
        await this.ScanAsync();

        var hits = await this.library.SearchAsync(word);

        Assert.Equal(2, hits.Count);
        Assert.Equal(await this.library.IdOf(inTitle), hits[0]!["documentId"]!.GetValue<string>());
        Assert.Equal(await this.library.IdOf(inBody), hits[1]!["documentId"]!.GetValue<string>());
        var snippet = hits[1]!["snippet"]!.GetValue<string>();
        Assert.Contains(word, snippet);
        Assert.InRange(snippet.Length, 1, 300);
        Assert.Equal(1, hits[1]!["page"]!.GetValue<int>());
    }

    [Fact]
    public async Task Markup_in_a_page_stays_text_and_hits_are_marked_with_private_use_characters()
    {
        var word = Word("тополинка");
        this.Folder.Add(LibraryFolder.Sp, 10, 8, "СП РК 77.08-1-2077", "Разметка", "008.docx", LibraryFolder.Docx([$"Текст 5 < 6 &amp;&amp; 7 > 3 и &lt;b&gt;жирный&lt;/b&gt; {word} потом конец"]));
        await this.ScanAsync();

        var snippet = (await this.library.SearchAsync(word))[0]!["snippet"]!.GetValue<string>();

        Assert.Contains("5 < 6 &amp;&amp; 7 > 3", snippet);
        Assert.DoesNotContain("<b>", snippet);
        Assert.Contains("" + word + "", snippet);
    }

    [Fact]
    public async Task Scans_are_not_searched()
    {
        var scan = this.Folder.Add(LibraryFolder.Sp, 10, 5, "СП РК 77.05-1-2077", "Скан", "005.pdf", LibraryFolder.Pdf("", "", Guid.NewGuid().ToString()[..4]));
        await this.ScanAsync();
        Assert.Equal("scan", await this.database.QueryAsync<string>($"select status from kodex.documents where sha256 = '{scan}'"));

        Assert.Empty(await this.library.SearchAsync("СП РК 77.05-1-2077"));
    }

    [Fact]
    public async Task Empty_or_long_query_is_refused()
    {
        foreach (var query in new[] { "", "%20", new string('а', 201) })
        {
            using var response = await this.library.GetAsync("/api/norms/search?q=" + query);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("query-invalid", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task Limit_caps_the_hits()
    {
        var word = Word("подорожник");
        for (var n = 1; n <= 3; n++)
        {
            this.Folder.Add(LibraryFolder.Sp, 10, 20 + n, $"СП РК 77.2{n}-1-2077", $"Нормы {word} {n}", $"02{n}.docx", LibraryFolder.Docx([$"Текст {n} {Guid.NewGuid()}"]));
        }
        await this.ScanAsync();

        using var response = await this.library.GetAsync($"/api/norms/search?q={Uri.EscapeDataString(word)}&limit=2");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsArray().Count);
    }

    [Fact]
    public async Task Search_narrows_to_a_section_and_to_one_document()
    {
        var word = Word("ромашка");
        var concrete = this.Folder.Add(LibraryFolder.Sp, 10, 31, "СП РК 77.31-1-2077", "Первый", "031.docx", LibraryFolder.Docx([$"Бетон и {word} {Guid.NewGuid()}"]));
        this.Folder.AddUnlisted(Path.Combine("Арматура", "СП РК 77.32-1-2077 Второй.docx"), LibraryFolder.Docx([$"Арматура и {word} {Guid.NewGuid()}"]));
        await this.ScanAsync();
        var first = await this.library.IdOf(concrete);

        Assert.Equal(2, (await this.library.SearchAsync(word)).Count);
        var inSection = await this.ReadAsync($"/api/norms/search?q={Uri.EscapeDataString(word)}&section={Uri.EscapeDataString("Арматура")}");
        Assert.Equal("Арматура", Assert.Single(inSection)!["section"]!.GetValue<string>());
        // A designation hit is narrowed too.
        Assert.Empty(await this.ReadAsync($"/api/norms/search?q={Uri.EscapeDataString("СП РК 77.31")}&section={Uri.EscapeDataString("Арматура")}"));
        var inDocument = await this.ReadAsync($"/api/norms/search?q={Uri.EscapeDataString(word)}&document={first}");
        Assert.Equal(first, Assert.Single(inDocument)!["documentId"]!.GetValue<string>());

        foreach (var document in new[] { Guid.NewGuid().ToString(), "not-an-id" })
        {
            using var response = await this.library.GetAsync($"/api/norms/search?q={Uri.EscapeDataString(word)}&document={document}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Contains("not-found", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task Sections_are_listed_with_their_indexed_documents()
    {
        this.Folder.Add(LibraryFolder.Sp, 10, 41, "СП РК 77.41-1-2077", "Первый", "041.docx", LibraryFolder.Docx([$"Текст {Guid.NewGuid()}"]));
        this.Folder.Add(LibraryFolder.Sp, 10, 42, "СП РК 77.42-1-2077", "Второй", "042.docx", LibraryFolder.Docx([$"Текст {Guid.NewGuid()}"]));
        this.Folder.AddUnlisted(Path.Combine("Арматура", "СП РК 77.43-1-2077 Третий.docx"), LibraryFolder.Docx([$"Текст {Guid.NewGuid()}"]));
        // A scan has no text to search, so its section is no filter.
        this.Folder.AddUnlisted(Path.Combine("Сканы", "СП РК 77.44-1-2077.pdf"), LibraryFolder.Pdf("", ""));
        await this.ScanAsync();

        var sections = await this.ReadAsync("/api/norms/sections");

        Assert.Equal(
            [("Арматура", 1), ("Свод правил Республики Казахстан (СП РК)", 2)],
            sections.Select(s => (s!["section"]!.GetValue<string>(), s["count"]!.GetValue<int>())));
    }

    [Theory]
    [InlineData("78.51-1")]
    [InlineData("EN 78.51")]
    [InlineData("СП РК EN 78.51-1")]
    public async Task A_designation_is_found_by_its_number_alone(string query)
    {
        var wanted = this.Folder.Add(LibraryFolder.Sp, 10, 51, "СП РК EN 78.51-1:2077", "Нужный", "051.docx", LibraryFolder.Docx([$"Текст {Guid.NewGuid()}"]));
        this.Folder.Add(LibraryFolder.Sp, 10, 52, "СП РК 178.51-1-2077", "Другой", "052.docx", LibraryFolder.Docx([$"Текст {Guid.NewGuid()}"]));
        await this.ScanAsync();

        var hits = await this.library.SearchAsync(query);

        Assert.Equal(await this.library.IdOf(wanted), hits[0]!["documentId"]!.GetValue<string>());
        Assert.DoesNotContain(hits, h => h!["title"]!.GetValue<string>() == "Другой");
    }

    [Fact]
    public async Task Sections_count_what_a_query_finds_and_a_section_lists_its_documents()
    {
        var word = Word("василёк");
        this.Folder.Add(LibraryFolder.Sp, 10, 61, "СП РК 77.62-1-2077", "Второй", "061.docx", LibraryFolder.Docx([$"Текст и {word} {Guid.NewGuid()}"]));
        this.Folder.Add(LibraryFolder.Sp, 10, 62, "СП РК 77.61-1-2077", "Первый", "062.docx", LibraryFolder.Docx([$"Текст {Guid.NewGuid()}"]));
        this.Folder.AddUnlisted(Path.Combine("Сканы", "СП РК 77.63-1-2077 Скан.pdf"), LibraryFolder.Pdf("", ""));
        await this.ScanAsync();
        const string sp = "Свод правил Республики Казахстан (СП РК)";

        var found = Assert.Single(await this.ReadAsync($"/api/norms/sections?q={Uri.EscapeDataString(word)}"))!;
        Assert.Equal((sp, 1), (found["section"]!.GetValue<string>(), found["count"]!.GetValue<int>()));
        Assert.Equal(1, Assert.Single(await this.ReadAsync("/api/norms/sections?q=77.61-1"))!["count"]!.GetValue<int>());

        var listed = await this.ReadAsync($"/api/norms/documents?section={Uri.EscapeDataString(sp)}");
        Assert.Equal(["Первый", "Второй"], listed.Select(d => d!["title"]!.GetValue<string>()));
        Assert.Equal("scan", Assert.Single(await this.ReadAsync($"/api/norms/documents?section={Uri.EscapeDataString("Сканы")}"))!["status"]!.GetValue<string>());
    }

    private async Task<System.Text.Json.Nodes.JsonArray> ReadAsync(string path)
    {
        using var response = await this.library.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode} {body}");
        return System.Text.Json.Nodes.JsonNode.Parse(body)!.AsArray();
    }

    private async Task ScanAsync()
    {
        this.Folder.Seal();
        Assert.Null((await this.library.ScanAsync()).Error);
    }

    // A word no other test has: the Russian stemmer needs Cyrillic, so the random hex is spelled in letters.
    private static string Word(string stem) =>
        stem + string.Concat(Guid.NewGuid().ToString("N")[..6].Select(c => "абвгдежзик"[char.IsDigit(c) ? c - '0' : c - 'a']));
}

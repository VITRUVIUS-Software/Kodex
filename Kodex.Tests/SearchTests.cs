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
    public async Task Pack_is_accepted_and_limit_caps_the_hits()
    {
        var word = Word("подорожник");
        for (var n = 1; n <= 3; n++)
        {
            this.Folder.Add(LibraryFolder.Sp, 10, 20 + n, $"СП РК 77.2{n}-1-2077", $"Нормы {word} {n}", $"02{n}.docx", LibraryFolder.Docx([$"Текст {n} {Guid.NewGuid()}"]));
        }
        await this.ScanAsync();

        using var response = await this.library.GetAsync($"/api/norms/search?q={Uri.EscapeDataString(word)}&limit=2&pack={Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsArray().Count);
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

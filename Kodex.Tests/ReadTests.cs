using System.Net;
using System.Text.Json.Nodes;
using Kodex.Tests.Testing;

namespace Kodex.Tests;

[Collection(nameof(LibraryApp))]
public sealed class ReadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly KodexDatabase database;

    public ReadTests(KodexDatabase database)
    {
        this.database = database;
    }

    [Fact]
    public async Task Document_page_and_file_are_returned()
    {
        await using var library = await LibraryApp.StartAsync(this.database, anonymousRead: true);
        var token = Guid.NewGuid().ToString();
        var content = LibraryFolder.Pdf($"Page {token} body text");
        var sha = library.Folder.Add(LibraryFolder.Sp, 10, 6, "СП РК 77.06-1-2077", "Файл", "норма 006.pdf", content);
        library.Folder.Seal();
        await library.ScanAsync();
        var id = await library.IdOf(sha);

        var meta = JsonNode.Parse(await (await library.GetAsync($"/api/norms/documents/{id}")).Content.ReadAsStringAsync(Ct))!;
        Assert.Equal(id, meta["id"]!.GetValue<string>());
        Assert.Equal("СП РК 77.06-1-2077", meta["designation"]!.GetValue<string>());
        Assert.Equal("норма 006.pdf", meta["fileName"]!.GetValue<string>());
        Assert.Equal("pdf", meta["format"]!.GetValue<string>());
        Assert.Equal("indexed", meta["status"]!.GetValue<string>());
        Assert.Null(meta["entry"]);
        Assert.Null(meta["reason"]);
        Assert.Equal(1, meta["pageCount"]!.GetValue<int>());
        Assert.Equal(64, meta["sha256"]!.GetValue<string>().Length);

        using var file = await library.GetAsync($"/api/norms/documents/{id}/file");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("application/pdf", file.Content.Headers.ContentType!.MediaType);
        Assert.Equal(content, await file.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("норма 006.pdf", file.Content.Headers.ContentDisposition!.FileNameStar);

        using var ok = await library.GetAsync($"/api/norms/documents/{id}/pages/1");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var page = JsonNode.Parse(await ok.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal(id, page["documentId"]!.GetValue<string>());
        Assert.Equal("СП РК 77.06-1-2077", page["designation"]!.GetValue<string>());
        Assert.Equal(1, page["page"]!.GetValue<int>());
        Assert.Equal(1, page["pageCount"]!.GetValue<int>());
        Assert.Contains(token, page["text"]!.GetValue<string>());

        foreach (var number in new[] { 0, 2, -1 })
        {
            using var missing = await library.GetAsync($"/api/norms/documents/{id}/pages/{number}");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Contains("page-not-found", await missing.Content.ReadAsStringAsync(Ct));
        }
        using var unknown = await library.GetAsync($"/api/norms/documents/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains("\"not-found\"", await unknown.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Missing_document_is_not_found()
    {
        await using var library = await LibraryApp.StartAsync(this.database, anonymousRead: true);
        var token = Guid.NewGuid().ToString("N");
        // A second file keeps the library non-empty: an empty one is taken for a mount that is not up.
        var gone = library.Folder.Add(LibraryFolder.Sp, 10, 1, "СП РК 77.31-1-2077", "Уйдёт", "gone.pdf", LibraryFolder.Pdf($"Gone {token}"));
        library.Folder.Add(LibraryFolder.Sp, 10, 2, "СП РК 77.32-1-2077", "Останется", "stays.pdf", LibraryFolder.Pdf($"Stays {Guid.NewGuid()} body text"));
        library.Folder.Seal();
        await library.ScanAsync();
        var id = await library.IdOf(gone);
        Assert.Single(await library.SearchAsync(token));

        File.Delete(Path.Combine(library.Folder.Path, LibraryFolder.Sp, "gone.pdf"));
        Assert.Equal(1, (await library.ScanAsync()).Missing);

        foreach (var path in new[] { "", "/file", "/pages/1" })
        {
            using var response = await library.GetAsync($"/api/norms/documents/{id}{path}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Contains("\"not-found\"", await response.Content.ReadAsStringAsync(Ct));
        }
        Assert.Empty(await library.SearchAsync(token));
        Assert.Empty(await library.SearchAsync("СП РК 77.31-1-2077"));
    }

    [Fact]
    public async Task Zip_entry_file_is_served_unpacked()
    {
        await using var library = await LibraryApp.StartAsync(this.database, anonymousRead: true);
        var docx = LibraryFolder.Docx([$"Entry {Guid.NewGuid()}"]);
        library.Folder.AddUnlisted("pack.zip", LibraryFolder.Zip(("dir/b.docx", docx), ("a.pdf", LibraryFolder.Pdf("Other"))));
        await library.ScanAsync();
        var id = (await this.database.QueryAsync<Guid>("select id from kodex.documents where entry = 'dir/b.docx'")).ToString();

        var meta = JsonNode.Parse(await (await library.GetAsync($"/api/norms/documents/{id}")).Content.ReadAsStringAsync(Ct))!;
        Assert.Equal("dir/b.docx", meta["entry"]!.GetValue<string>());
        Assert.Equal("b.docx", meta["fileName"]!.GetValue<string>());

        using var file = await library.GetAsync($"/api/norms/documents/{id}/file");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.document", file.Content.Headers.ContentType!.MediaType);
        Assert.Equal(docx, await file.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task Unreadable_file_is_file_missing()
    {
        await using var library = await LibraryApp.StartAsync(this.database, anonymousRead: true);
        var plain = library.Folder.Add(LibraryFolder.Sp, 10, 1, "СП РК 77.51-1-2077", "Занятый", "locked.pdf", LibraryFolder.Pdf($"Locked {Guid.NewGuid()} body text"));
        library.Folder.AddUnlisted("locked.zip", LibraryFolder.Zip(("inner.pdf", LibraryFolder.Pdf($"Inner {Guid.NewGuid()} body text"))));
        library.Folder.Seal();
        await library.ScanAsync();
        var ids = new[] { await library.IdOf(plain), (await this.database.QueryAsync<Guid>("select id from kodex.documents where entry = 'inner.pdf'")).ToString() };

        // A copy in progress holds the file: it is there, but cannot be opened.
        using (new FileStream(Path.Combine(library.Folder.Path, LibraryFolder.Sp, "locked.pdf"), FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(Path.Combine(library.Folder.Path, "locked.zip"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            foreach (var id in ids)
            {
                using var response = await library.GetAsync($"/api/norms/documents/{id}/file");
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                Assert.Contains("\"file-missing\"", await response.Content.ReadAsStringAsync(Ct));
            }
        }
    }

    [Fact]
    public async Task Anonymous_read_off_closes_every_norms_endpoint_but_not_info()
    {
        await using var library = await LibraryApp.StartAsync(this.database, anonymousRead: false);
        var sha = library.Folder.Add(LibraryFolder.Sp, 10, 1, "СП РК 77.41-1-2077", "Закрытый", "closed.pdf", LibraryFolder.Pdf($"Closed {Guid.NewGuid()} body text"));
        library.Folder.Seal();
        await library.ScanAsync();
        var id = await library.IdOf(sha);

        foreach (var path in new[] { "search?q=closed", $"documents/{id}", $"documents/{id}/pages/1", $"documents/{id}/file" })
        {
            using var response = await library.GetAsync("/api/norms/" + path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var info = await library.GetAsync("/api/info");
        Assert.Equal(HttpStatusCode.OK, info.StatusCode);
        var body = JsonNode.Parse(await info.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal("Kodex", body["name"]!.GetValue<string>());
        Assert.False(body["anonymousRead"]!.GetValue<bool>());
        Assert.False(body["sso"]!.GetValue<bool>());
        Assert.Equal(1, body["documents"]!.GetValue<int>());
        Assert.False(string.IsNullOrEmpty(body["version"]!.GetValue<string>()));
    }
}

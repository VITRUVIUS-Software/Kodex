using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Kodex.Library;
using Kodex.Tests.Testing;

namespace Kodex.Tests;

[Collection(nameof(LibraryApp))]
public sealed class OcrTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly KodexDatabase database;

    public OcrTests(KodexDatabase database)
    {
        this.database = database;
    }

    [Fact]
    public async Task Recognized_scan_is_marked_wherever_validity_goes_and_counted()
    {
        await using var library = await LibraryApp.StartAsync(this.database, anonymousRead: true);
        var word = "гравий" + string.Concat(Guid.NewGuid().ToString("N")[..6].Select(c => "абвгдежзик"[char.IsDigit(c) ? c - '0' : c - 'a']));
        var scan = library.Folder.Add(LibraryFolder.Sp, 10, 91, "СП РК 77.91-1-2077", "Распознанный", "scan.pdf", LibraryFolder.Pdf(""));
        var blank = library.Folder.Add(LibraryFolder.Sp, 10, 92, "СП РК 77.92-1-2077", "Пустой", "blank.pdf", LibraryFolder.Pdf("", ""));
        var text = library.Folder.Add(LibraryFolder.Sp, 10, 93, "СП РК 77.93-1-2077", "Обычный", "text.docx", LibraryFolder.Docx([$"Обычный текст про {word}"]));
        library.Folder.Seal();
        await library.ScanAsync(scanner =>
        {
            scanner.CanRecognize = () => true;
            scanner.Recognize = (pdf, _, _) => Task.FromResult(Path.GetFileName(pdf) == "scan.pdf"
                ? new Extraction(Extraction.Indexed, [$"Распознанный текст про {word}. Кірпіш қабырға беріктігін өлшеу әдістері."])
                : Extraction.Refused(Extraction.Scan, "ocr: no text"));
        });
        var scanId = await library.IdOf(scan);
        var textId = await library.IdOf(text);
        var (_, adminKey) = await library.App.AddPersonAsync("Администратор", admin: true);
        using var admin = library.App.Client(adminKey);

        var hits = await library.SearchAsync(word);
        Assert.True(Hit(hits, scanId)["ocr"]!.GetValue<bool>());
        Assert.False(Hit(hits, textId)["ocr"]!.GetValue<bool>());
        // Kazakh words of a recognized page are found like Russian ones.
        Assert.True(Hit(await library.SearchAsync("қабырға"), scanId)["ocr"]!.GetValue<bool>());
        Hit(await library.SearchAsync("өлшеу"), scanId);

        Assert.True((await ReadAsync(library.Client, $"/api/norms/documents/{scanId}"))["ocr"]!.GetValue<bool>());
        Assert.False((await ReadAsync(library.Client, $"/api/norms/documents/{textId}"))["ocr"]!.GetValue<bool>());
        Assert.True((await ReadAsync(library.Client, $"/api/norms/documents/{scanId}/pages/1"))["ocr"]!.GetValue<bool>());
        var listed = (await ReadAsync(library.Client, "/api/norms/documents")).AsArray();
        Assert.True(Row(listed, scanId)["ocr"]!.GetValue<bool>());
        Assert.False(Row(listed, await library.IdOf(blank))["ocr"]!.GetValue<bool>());

        using var created = await admin.PostAsJsonAsync("/api/packs", new { name = "Сканы", visibility = "everyone" }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var pack = JsonNode.Parse(await created.Content.ReadAsStringAsync(Ct))!["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/packs/{pack}/documents/{scanId}", null, Ct)).StatusCode);
        var packed = (await ReadAsync(admin, "/api/packs")).AsArray().Single(p => p!["id"]!.GetValue<string>() == pack)!;
        Assert.True(Row(packed["documents"]!.AsArray(), scanId)["ocr"]!.GetValue<bool>());

        var state = await ReadAsync(admin, "/api/admin/state");
        Assert.Equal(1, state["counts"]!["recognized"]!.GetValue<int>());
        Assert.Equal(1, state["counts"]!["unrecognized"]!.GetValue<int>());
        Assert.Equal(1, state["counts"]!["scan"]!.GetValue<int>());
        Assert.False(state["scan"]!["recognizing"]!.GetValue<bool>());
        Assert.Equal(0, state["scan"]!["pages"]!.GetValue<int>());
    }

    [Fact]
    public async Task Ocr_reads_a_real_scan()
    {
        Assert.SkipUnless(Ocr.Available(), "pdftoppm and tesseract with rus, kaz and osd are not on PATH");
        var pages = new List<(int, int)>();

        var extraction = await Ocr.PagesAsync(Path.Combine(AppContext.BaseDirectory, "scan.pdf"), (n, total) => pages.Add((n, total)), Ct);

        Assert.Equal(Extraction.Indexed, extraction.Status);
        Assert.Equal([(1, 1)], pages);
        var page = Assert.Single(extraction.Pages);
        Assert.Contains("кладка", page, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("қабырға", page, StringComparison.OrdinalIgnoreCase);
    }

    private static JsonNode Hit(JsonArray hits, string id) => hits.First(h => h!["documentId"]!.GetValue<string>() == id)!;

    private static JsonNode Row(JsonArray rows, string id) => rows.Single(d => d!["id"]!.GetValue<string>() == id)!;

    private static async Task<JsonNode> ReadAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode} {body}");
        return JsonNode.Parse(body)!;
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Kodex.Tests.Testing;

namespace Kodex.Tests;

[Collection(nameof(LibraryApp))]
public sealed class ValidityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly KodexDatabase database;

    public ValidityTests(KodexDatabase database)
    {
        this.database = database;
    }

    [Fact]
    public async Task Administrator_marks_a_document_replaced_and_everyone_sees_it()
    {
        await using var library = await LibraryApp.StartAsync(this.database, anonymousRead: true);
        var word = Word();
        var old = library.Folder.Add(LibraryFolder.Sp, 10, 81, "СП РК 77.81-1-2077", "Старая редакция", "old.docx", LibraryFolder.Docx([$"Старая {word} {Guid.NewGuid()}"]));
        var @new = library.Folder.Add(LibraryFolder.Sp, 10, 82, "СП РК 77.81-1-2078", "Новая редакция", "new.docx", LibraryFolder.Docx([$"Новая {word} {Guid.NewGuid()}"]));
        library.Folder.Seal();
        await library.ScanAsync();
        var oldId = await library.IdOf(old);
        var newId = await library.IdOf(@new);
        var (_, adminKey) = await library.App.AddPersonAsync("Администратор", admin: true);
        using var admin = library.App.Client(adminKey);

        var fresh = await CardAsync(library, oldId);
        Assert.Equal("in-force", fresh["validity"]!.GetValue<string>());
        Assert.Null(fresh["replacedBy"]);

        // Typed as people type it: the replacement is found by its designation key, not the exact spelling.
        var card = await PutAsync(admin, oldId, new { validity = "replaced", replacedBy = "  сп рк 77.81-1-2078 ", note = " Приказ № 1 " }, HttpStatusCode.OK);
        Assert.Equal("replaced", card["validity"]!.GetValue<string>());
        Assert.Equal("сп рк 77.81-1-2078", card["replacedBy"]!.GetValue<string>());
        Assert.Equal(newId, card["replacedById"]!.GetValue<string>());
        Assert.Equal("Приказ № 1", card["validityNote"]!.GetValue<string>());
        Assert.NotNull(card["validitySetAt"]);

        // Anonymous readers see it on the card, in search and in the list; the replaced document is still found.
        var read = await CardAsync(library, oldId);
        Assert.Equal(newId, read["replacedById"]!.GetValue<string>());
        var hit = (await library.SearchAsync(word)).Single(h => h!["documentId"]!.GetValue<string>() == oldId)!;
        Assert.Equal("replaced", hit["validity"]!.GetValue<string>());
        Assert.Equal("сп рк 77.81-1-2078", hit["replacedBy"]!.GetValue<string>());
        var other = (await library.SearchAsync(word)).Single(h => h!["documentId"]!.GetValue<string>() == newId)!;
        Assert.Equal("in-force", other["validity"]!.GetValue<string>());
        var listed = JsonNode.Parse(await (await library.GetAsync("/api/norms/documents")).Content.ReadAsStringAsync(Ct))!.AsArray()
            .Single(d => d!["id"]!.GetValue<string>() == oldId)!;
        Assert.Equal("replaced", listed["validity"]!.GetValue<string>());

        var state = JsonNode.Parse(await (await admin.GetAsync("/api/admin/state", Ct)).Content.ReadAsStringAsync(Ct))!;
        Assert.Equal(1, state["counts"]!["replaced"]!.GetValue<int>());
        Assert.Equal(0, state["counts"]!["withdrawn"]!.GetValue<int>());

        var page = JsonNode.Parse(await (await library.GetAsync($"/api/norms/documents/{oldId}/pages/1")).Content.ReadAsStringAsync(Ct))!;
        Assert.Equal("replaced", page["validity"]!.GetValue<string>());
        Assert.NotNull(page["replacedBy"]);

        // A scan never touches what an administrator said.
        await library.ScanAsync();
        Assert.Equal("replaced", (await CardAsync(library, oldId))["validity"]!.GetValue<string>());

        // Withdrawn keeps the note and drops the replacement; in force drops both.
        var withdrawn = await PutAsync(admin, oldId, new { validity = "withdrawn", replacedBy = "СП РК 77.81-1-2078", note = "Отменён" }, HttpStatusCode.OK);
        Assert.Null(withdrawn["replacedBy"]);
        Assert.Null(withdrawn["replacedById"]);
        Assert.Equal("Отменён", withdrawn["validityNote"]!.GetValue<string>());
        var back = await PutAsync(admin, oldId, new { validity = "in-force", note = "x" }, HttpStatusCode.OK);
        Assert.Null(back["validityNote"]);
    }

    [Fact]
    public async Task Replacement_outside_the_library_has_no_link()
    {
        await using var library = await LibraryApp.StartAsync(this.database, anonymousRead: true);
        var sha = library.Folder.Add(LibraryFolder.Sp, 10, 83, "СП РК 77.83-1-2077", "Одна", "one.docx", LibraryFolder.Docx([$"Одна {Guid.NewGuid()} body"]));
        library.Folder.Seal();
        await library.ScanAsync();
        var id = await library.IdOf(sha);
        var (_, adminKey) = await library.App.AddPersonAsync("Администратор", admin: true);
        using var admin = library.App.Client(adminKey);

        var card = await PutAsync(admin, id, new { validity = "replaced", replacedBy = "ГОСТ 99999-2099" }, HttpStatusCode.OK);
        Assert.Equal("ГОСТ 99999-2099", card["replacedBy"]!.GetValue<string>());
        Assert.Null(card["replacedById"]);
    }

    [Fact]
    public async Task Only_an_administrator_sets_validity_and_bad_input_is_refused()
    {
        await using var library = await LibraryApp.StartAsync(this.database, anonymousRead: true);
        var sha = library.Folder.Add(LibraryFolder.Sp, 10, 84, "СП РК 77.84-1-2077", "Одна", "one.docx", LibraryFolder.Docx([$"Одна {Guid.NewGuid()} body"]));
        library.Folder.Seal();
        await library.ScanAsync();
        var id = await library.IdOf(sha);
        var (_, adminKey) = await library.App.AddPersonAsync("Администратор", admin: true);
        var (_, readerKey) = await library.App.AddPersonAsync("Айгуль");
        using var admin = library.App.Client(adminKey);
        using var reader = library.App.Client(readerKey);
        var body = new { validity = "withdrawn" };

        await PutAsync(library.Client, id, body, HttpStatusCode.Unauthorized);
        await PutAsync(reader, id, body, HttpStatusCode.Forbidden);
        await ExpectAsync(admin, id, new { validity = "cancelled" }, "validity-invalid");
        await ExpectAsync(admin, id, new { validity = (string?)null }, "validity-invalid");
        await ExpectAsync(admin, id, new { validity = "replaced", replacedBy = "  " }, "replaced-by-required");
        await ExpectAsync(admin, id, new { validity = "replaced", replacedBy = new string('А', 201) }, "replaced-by-too-long");
        await ExpectAsync(admin, id, new { validity = "withdrawn", note = new string('А', 501) }, "note-too-long");
        await PutAsync(admin, Guid.NewGuid().ToString(), body, HttpStatusCode.NotFound);
        Assert.Equal("in-force", (await CardAsync(library, id))["validity"]!.GetValue<string>());
    }

    private static string Word() =>
        "гравий" + string.Concat(Guid.NewGuid().ToString("N")[..6].Select(c => "абвгдежзик"[char.IsDigit(c) ? c - '0' : c - 'a']));

    private static async Task<JsonNode> CardAsync(LibraryApp library, string id) =>
        JsonNode.Parse(await (await library.GetAsync($"/api/norms/documents/{id}")).Content.ReadAsStringAsync(Ct))!;

    private static async Task<JsonNode> PutAsync(HttpClient client, string id, object body, HttpStatusCode status)
    {
        using var response = await client.PutAsJsonAsync($"/api/norms/documents/{id}/validity", body, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {text}");
        return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
    }

    private static async Task ExpectAsync(HttpClient client, string id, object body, string code) =>
        Assert.Contains($"\"{code}\"", (await PutAsync(client, id, body, HttpStatusCode.BadRequest)).ToJsonString());
}

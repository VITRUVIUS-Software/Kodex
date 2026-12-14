using System.Net;
using System.Net.Http.Json;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using Kodex.Library;
using Kodex.Tests.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Kodex.Tests;

// Scans and changes the settings row, so it runs apart from the other tests that read them.
[Collection(nameof(LibraryApp))]
public sealed class AdminTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly KodexDatabase database;

    public AdminTests(KodexDatabase database)
    {
        this.database = database;
    }

    [Fact]
    public async Task Reader_is_403_on_admin_endpoints()
    {
        await using var app = this.database.App();
        var (_, key) = await app.AddPersonAsync("Читатель");
        using var client = app.Client(key);

        foreach (var path in new[] { "/api/admin/state", "/api/admin/problems", "/api/admin/problems.csv", "/api/admin/people", "/api/admin/settings" })
        {
            using var response = await client.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using var scan = await client.PostAsync("/api/admin/scan", null, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, scan.StatusCode);
        using var add = await client.PostAsJsonAsync("/api/admin/people", new { name = "Х", note = "" }, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, add.StatusCode);
        using var put = await client.PutAsJsonAsync("/api/admin/settings", new { name = "Х", anonymousRead = true, ssoAccess = "all", scanMinutes = 10, cloudFragments = true }, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        using var delete = await client.DeleteAsync($"/api/admin/people/{Guid.NewGuid()}", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
    }

    [Fact]
    public async Task Second_scan_request_while_one_runs_is_409()
    {
        await using var library = await LibraryApp.StartAsync(this.database, anonymousRead: false);
        library.Folder.Add(LibraryFolder.Sp, 10, 1, "СП РК 1", "Т", "a.pdf", LibraryFolder.Pdf("Heavy concrete, technical requirements and test methods"));
        library.Folder.Seal();
        var (_, key) = await library.App.AddPersonAsync("Админ скана", admin: true);
        using var client = library.App.Client(key);
        var state = library.App.Services.GetRequiredService<ScanState>();

        // The timer or another admin holds the scan.
        Assert.True(state.TryStart());
        try
        {
            using var refused = await client.PostAsync("/api/admin/scan", null, Ct);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Contains("scan-running", await refused.Content.ReadAsStringAsync(Ct));
            var running = await ReadAsync(client, "/api/admin/state");
            Assert.True(running["scan"]!["running"]!.GetValue<bool>());
        }
        finally
        {
            state.Finish(new ScanSummary(0, 0, 0, 0, 0, null));
        }

        var scanned = await ScanAsync(client);
        Assert.Equal(1, scanned["scan"]!["last"]!["indexed"]!.GetValue<int>());
        Assert.Empty(scanned["scan"]!["last"]!["unlisted"]!.AsArray());
        Assert.Equal(1, scanned["counts"]!["indexed"]!.GetValue<int>());
        Assert.Equal(1, scanned["pages"]!.GetValue<int>());
        Assert.True(scanned["databaseBytes"]!.GetValue<long>() > 0);
        Assert.True(scanned["libraryBytes"]!.GetValue<long>() > 0);
    }

    [Fact]
    public async Task State_names_the_folders_the_scan_could_not_list()
    {
        // Under Linux a file name over 255 bytes breaks its folder's listing; a folder denied by an ACL breaks the same way.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the folder is made unlistable with a Windows ACL");
        await using var library = await LibraryApp.StartAsync(this.database, anonymousRead: false);
        library.Folder.AddUnlisted(Path.Combine("МЧС", "b.pdf"), LibraryFolder.Pdf("Text of a norm in a folder"));
        library.Folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        var (_, key) = await library.App.AddPersonAsync("Админ папок", admin: true);
        using var client = library.App.Client(key);

        if (OperatingSystem.IsWindows())
        {
            var directory = new DirectoryInfo(Path.Combine(library.Folder.Path, "МЧС"));
            var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
            var security = directory.GetAccessControl();
            security.AddAccessRule(deny);
            directory.SetAccessControl(security);
            JsonNode scanned;
            try
            {
                scanned = await ScanAsync(client);
            }
            finally
            {
                security.RemoveAccessRule(deny);
                directory.SetAccessControl(security);
            }

            var last = scanned["scan"]!["last"]!;
            Assert.Null(last["error"]);
            Assert.Equal(1, last["indexed"]!.GetValue<int>());
            Assert.Equal(["МЧС"], last["unlisted"]!.AsArray().Select(f => f!.GetValue<string>()));
        }
    }

    [Fact]
    public async Task State_says_when_the_timer_scans_next()
    {
        var folder = Directory.CreateTempSubdirectory("kodex-empty-");
        try
        {
            await using var app = this.database.App(settings: new() { ["Kodex:ScanMinutes"] = "60", ["Kodex:Library"] = folder.FullName });
            var (_, key) = await app.AddPersonAsync("Админ таймера", admin: true);
            using var client = app.Client(key);

            // The timer scans at start, then waits an hour.
            JsonNode state;
            var deadline = DateTime.UtcNow.AddSeconds(30);
            do
            {
                await Task.Delay(50, Ct);
                state = await ReadAsync(client, "/api/admin/state");
            }
            while (state["scan"]!["nextAt"] is null && DateTime.UtcNow < deadline);
            var nextAt = state["scan"]!["nextAt"]!.GetValue<DateTimeOffset>();
            var finishedAt = state["scan"]!["finishedAt"]!.GetValue<DateTimeOffset>();
            Assert.InRange(nextAt - finishedAt, TimeSpan.FromMinutes(59), TimeSpan.FromMinutes(61));
        }
        finally
        {
            folder.Delete(true);
        }

        // With the timer off there is no next scan.
        await using var off = this.database.App();
        var (_, offKey) = await off.AddPersonAsync("Админ без таймера", admin: true);
        using var offClient = off.Client(offKey);
        Assert.Null((await ReadAsync(offClient, "/api/admin/state"))["scan"]!["nextAt"]);
    }

    [Fact]
    public async Task New_key_replaces_the_old_one()
    {
        await using var app = this.database.App();
        var (_, admin) = await app.AddPersonAsync("Админ ключей", admin: true);
        using var client = app.Client(admin);

        using var created = await client.PostAsJsonAsync("/api/admin/people", new { name = "  Лаборант  ", note = "ОТК" }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var person = JsonNode.Parse(await created.Content.ReadAsStringAsync(Ct))!;
        var id = person["id"]!.GetValue<string>();
        var oldKey = person["key"]!.GetValue<string>();
        using (var old = app.Client(oldKey))
        {
            Assert.Equal(HttpStatusCode.OK, (await old.GetAsync("/api/me", Ct)).StatusCode);
        }

        using var replaced = await client.PostAsync($"/api/admin/people/{id}/key", null, Ct);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var newKey = JsonNode.Parse(await replaced.Content.ReadAsStringAsync(Ct))!["key"]!.GetValue<string>();

        using (var old = app.Client(oldKey))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await old.GetAsync("/api/me", Ct)).StatusCode);
        }
        using (var fresh = app.Client(newKey))
        {
            Assert.Equal(HttpStatusCode.OK, (await fresh.GetAsync("/api/me", Ct)).StatusCode);
        }

        var listed = (await ReadAsync(client, "/api/admin/people")).AsArray().Single(p => p!["id"]!.GetValue<string>() == id)!;
        Assert.Equal("Лаборант", listed["name"]!.GetValue<string>());
        Assert.Equal("ОТК", listed["note"]!.GetValue<string>());
        Assert.Equal("key", listed["signIn"]!.GetValue<string>());
        Assert.Equal(newKey[^4..], listed["keyHint"]!.GetValue<string>());
        Assert.True(listed["admitted"]!.GetValue<bool>());

        using var revoked = await client.DeleteAsync($"/api/admin/people/{id}/key", Ct);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        using (var fresh = app.Client(newKey))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await fresh.GetAsync("/api/me", Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task Admin_cannot_remove_themselves()
    {
        await using var app = this.database.App();
        var (me, key) = await app.AddPersonAsync("Единственный админ", admin: true);
        var (other, otherKey) = await app.AddPersonAsync("Уходящий");
        using var client = app.Client(key);

        foreach (var response in new[]
        {
            await client.DeleteAsync($"/api/admin/people/{me}", Ct),
            await client.PatchAsJsonAsync($"/api/admin/people/{me}", new { admin = false }, Ct),
            await client.PatchAsJsonAsync($"/api/admin/people/{me}", new { admitted = false }, Ct),
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("self-change", await response.Content.ReadAsStringAsync(Ct));
        }
        using var renamed = await client.PatchAsJsonAsync($"/api/admin/people/{me}", new { name = "Главный" }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);

        using var removed = await client.DeleteAsync($"/api/admin/people/{other}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        using (var gone = app.Client(otherKey))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await gone.GetAsync("/api/me", Ct)).StatusCode);
        }
        Assert.DoesNotContain((await ReadAsync(client, "/api/admin/people")).AsArray(), p => p!["id"]!.GetValue<string>() == other.ToString());
        using var again = await client.DeleteAsync($"/api/admin/people/{other}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task Problems_list_scans_and_unsupported_with_reasons()
    {
        await using var library = await LibraryApp.StartAsync(this.database, anonymousRead: false);
        library.Folder.Add(LibraryFolder.Sp, 10, 1, "СП РК 1", "Т", "ok.pdf", LibraryFolder.Pdf("Heavy concrete, technical requirements and test methods"));
        library.Folder.Add(LibraryFolder.Sp, 10, 2, "СП РК 2", "Т", "скан.pdf", LibraryFolder.Pdf(""));
        library.Folder.AddUnlisted("заметки.xyz", [1, 2, 3]);
        // A formula-looking name and a comma: the CSV must neither run the one nor split on the other.
        library.Folder.AddUnlisted("=HYPERLINK(1, 2).xyz", [4, 5, 6]);
        library.Folder.Seal();
        await library.ScanAsync();
        var (_, key) = await library.App.AddPersonAsync("Админ проблем", admin: true);
        using var client = library.App.Client(key);

        var all = (await ReadAsync(client, "/api/admin/problems")).AsArray();
        Assert.Equal(3, all.Count);
        var scan = all.Single(p => p!["status"]!.GetValue<string>() == "scan")!;
        Assert.Equal($"{LibraryFolder.Sp}/скан.pdf", scan["path"]!.GetValue<string>());
        Assert.Equal("no text layer", scan["reason"]!.GetValue<string>());
        Assert.Null(scan["entry"]);
        Assert.NotNull(scan["indexedAt"]);
        // The id opens the card of a document that is not in the search.
        var card = await ReadAsync(client, $"/api/norms/documents/{scan["id"]!.GetValue<Guid>()}");
        Assert.Equal("scan", card["status"]!.GetValue<string>());
        var unsupported = all.Single(p => p!["path"]!.GetValue<string>() == "заметки.xyz")!;
        Assert.Equal("unsupported", unsupported["status"]!.GetValue<string>());
        Assert.Equal("unknown format (unknown)", unsupported["reason"]!.GetValue<string>());

        var scans = (await ReadAsync(client, "/api/admin/problems?status=scan")).AsArray();
        Assert.Equal("scan", Assert.Single(scans)!["status"]!.GetValue<string>());

        using var csv = await client.GetAsync("/api/admin/problems.csv", Ct);
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("kodex-problems.csv", csv.Content.Headers.ContentDisposition!.FileName);
        var bytes = await csv.Content.ReadAsByteArrayAsync(Ct);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var lines = System.Text.Encoding.UTF8.GetString(bytes[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("path,entry,status,reason,indexedAt", lines[0]);
        Assert.Equal(4, lines.Length);
        Assert.Contains(lines, l => l.StartsWith("\"'=HYPERLINK(1, 2).xyz\",,unsupported,", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith($"{LibraryFolder.Sp}/скан.pdf,,scan,no text layer,", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Settings_round_trip_and_validation()
    {
        await using var app = this.database.App();
        var (_, key) = await app.AddPersonAsync("Админ настроек", admin: true);
        using var client = app.Client(key);
        var before = await ReadAsync(client, "/api/admin/settings");
        try
        {
            using var saved = await client.PutAsJsonAsync("/api/admin/settings", new { name = " ЦЛ Астана ", anonymousRead = true, ssoAccess = "all", scanMinutes = 30, cloudFragments = false }, Ct);
            Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
            var after = await ReadAsync(client, "/api/admin/settings");
            Assert.Equal("ЦЛ Астана", after["name"]!.GetValue<string>());
            Assert.True(after["anonymousRead"]!.GetValue<bool>());
            Assert.Equal("all", after["ssoAccess"]!.GetValue<string>());
            Assert.Equal(30, after["scanMinutes"]!.GetValue<int>());
            // The cache is forgotten: the instance name shows at once.
            Assert.Contains("ЦЛ Астана", await (await client.GetAsync("/api/info", Ct)).Content.ReadAsStringAsync(Ct));
            Assert.Equal(30, (await ReadAsync(client, "/api/admin/state"))["scanMinutes"]!.GetValue<int>());

            foreach (var invalid in new object[]
            {
                new { name = "ЦЛ", anonymousRead = false, ssoAccess = "all", scanMinutes = 0, cloudFragments = false },
                new { name = "ЦЛ", anonymousRead = false, ssoAccess = "all", scanMinutes = 1441, cloudFragments = false },
                new { name = "  ", anonymousRead = false, ssoAccess = "all", scanMinutes = 10, cloudFragments = false },
                new { name = new string('я', 121), anonymousRead = false, ssoAccess = "all", scanMinutes = 10, cloudFragments = false },
                new { name = "ЦЛ", anonymousRead = false, ssoAccess = "some", scanMinutes = 10, cloudFragments = false },
                new { name = "ЦЛ", ssoAccess = "all", scanMinutes = 10, cloudFragments = false },
            })
            {
                using var refused = await client.PutAsJsonAsync("/api/admin/settings", invalid, Ct);
                Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
                Assert.Contains("settings-invalid", await refused.Content.ReadAsStringAsync(Ct));
            }
        }
        finally
        {
            using var restored = await client.PutAsJsonAsync("/api/admin/settings", before, Ct);
            Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);
        }
    }

    [Fact]
    public async Task Cloud_fragments_are_off_until_an_admin_allows_them()
    {
        await using var app = this.database.App();
        var (_, key) = await app.AddPersonAsync("Админ облака", admin: true);
        using var client = app.Client(key);
        using var anonymous = app.CreateClient();
        var before = await ReadAsync(client, "/api/admin/settings");
        Assert.False(before["cloudFragments"]!.GetValue<bool>());
        Assert.False((await ReadAsync(anonymous, "/api/info"))["cloudFragments"]!.GetValue<bool>());
        try
        {
            var allowed = before.DeepClone();
            allowed["cloudFragments"] = true;
            using var saved = await client.PutAsJsonAsync("/api/admin/settings", allowed, Ct);
            Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
            Assert.True((await ReadAsync(client, "/api/admin/settings"))["cloudFragments"]!.GetValue<bool>());
            // The cache is forgotten: Studio learns it at once.
            Assert.True((await ReadAsync(anonymous, "/api/info"))["cloudFragments"]!.GetValue<bool>());

            // Required like the others: an old client must not quietly switch it off.
            var missing = before.DeepClone().AsObject();
            missing.Remove("cloudFragments");
            using var refused = await client.PutAsJsonAsync("/api/admin/settings", missing, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Contains("settings-invalid", await refused.Content.ReadAsStringAsync(Ct));
            Assert.True((await ReadAsync(client, "/api/admin/settings"))["cloudFragments"]!.GetValue<bool>());
        }
        finally
        {
            using var restored = await client.PutAsJsonAsync("/api/admin/settings", before, Ct);
            Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);
        }
    }

    // Asks for a scan and waits until it is over; returns the state then.
    private static async Task<JsonNode> ScanAsync(HttpClient client)
    {
        using var accepted = await client.PostAsync("/api/admin/scan", null, Ct);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        JsonNode scanned;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        do
        {
            await Task.Delay(50, Ct);
            scanned = await ReadAsync(client, "/api/admin/state");
        }
        while (scanned["scan"]!["running"]!.GetValue<bool>() && DateTime.UtcNow < deadline);
        Assert.False(scanned["scan"]!["running"]!.GetValue<bool>());
        return scanned;
    }

    private static async Task<JsonNode> ReadAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {response.StatusCode} {body}");
        return JsonNode.Parse(body)!;
    }
}

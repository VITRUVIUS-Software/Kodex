using System.Security.AccessControl;
using System.Security.Principal;
using Kodex.Library;
using Kodex.Tests.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kodex.Tests;

// Tests of the library collection run one after another: each test may empty the index.
[Collection(nameof(LibraryApp))]
public sealed class ScannerTests : IAsyncLifetime, IDisposable
{
    private readonly KodexDatabase database;
    private readonly LibraryFolder folder = new();
    private readonly WebApplicationFactory<Program> app;

    public ScannerTests(KodexDatabase database)
    {
        this.database = database;
        this.app = database.App(settings: new() { ["Kodex:Library"] = this.folder.Path });
    }

    // Every test starts from an empty index: rows of an earlier test would be "missing" in this folder.
    public async ValueTask InitializeAsync()
    {
        await this.database.QueryAsync<int>("delete from kodex.pack_documents; delete from kodex.packs; delete from kodex.marks; delete from kodex.favorites; delete from kodex.passages; delete from kodex.pages; delete from kodex.documents; select 0");
    }

    public ValueTask DisposeAsync() => this.app.DisposeAsync();

    public void Dispose() => this.folder.Dispose();

    private async Task<ScanSummary> ScanAsync(
        Action<string>? reading = null,
        Func<DirectoryInfo, IEnumerable<FileSystemInfo>, IEnumerable<FileSystemInfo>>? listing = null,
        Func<string, Action<int, int>?, CancellationToken, Task<Extraction>>? recognize = null,
        CancellationToken? cancellation = null,
        Func<IReadOnlyList<string>, float[][]>? embed = null)
    {
        await using var scope = this.app.Services.CreateAsyncScope();
        var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();
        scanner.Reading = reading;
        if (listing is not null)
        {
            var real = scanner.Listing;
            scanner.Listing = folder => listing(folder, real(folder));
        }
        // No Tesseract unless a test brings its own: the real one, where installed, would make scans slow and the results vary.
        scanner.CanRecognize = () => recognize is not null;
        scanner.Recognize = recognize ?? ((_, _, _) => throw new InvalidOperationException("No recognition in this test"));
        // No model either, unless a test brings one.
        scanner.CanEmbed = () => embed is not null;
        scanner.Embed = embed ?? (_ => throw new InvalidOperationException("No model in this test"));
        return await scanner.RunAsync(cancellation ?? TestContext.Current.CancellationToken);
    }

    private async Task<List<Document>> DocumentsAsync()
    {
        await using var scope = this.app.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<KodexDbContext>().Set<Document>().AsNoTracking()
            .OrderBy(d => d.Path).ThenBy(d => d.Entry).ToListAsync(TestContext.Current.CancellationToken);
    }

    private Task<long> PagesAsync(Document document) =>
        this.database.QueryAsync<long>($"select count(*) from kodex.pages where document_id = '{document.Id}'");

    private Task<string> TextAsync(Document document) =>
        this.database.QueryAsync<string>($"select string_agg(text, ' ' order by number) from kodex.pages where document_id = '{document.Id}'");

    [Fact]
    public async Task New_pdf_is_indexed_with_its_pages()
    {
        this.folder.AddUnlisted(Path.Combine("МЧС", "ГОСТ 1-2000 Огнестойкость.pdf"), LibraryFolder.Pdf("Fire resistance of walls", "Second page about doors"));

        var summary = await this.ScanAsync();

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.Equal(1, summary.Indexed);
        Assert.Equal("МЧС/ГОСТ 1-2000 Огнестойкость.pdf", document.Path);
        Assert.Null(document.Entry);
        Assert.Equal("ГОСТ 1-2000", document.Designation);
        Assert.Equal("indexed", document.Status);
        Assert.Equal("pdf", document.Format);
        Assert.Equal(2, document.PageCount);
        Assert.Equal(2, await this.PagesAsync(document));
        Assert.Equal(1L, await this.database.QueryAsync<long>($"select count(*) from kodex.pages where document_id = '{document.Id}' and search @@ to_tsquery('russian', 'doors')"));
    }

    [Fact]
    public async Task Validity_set_during_a_scan_survives_it()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Old wording of the norm"));
        await this.ScanAsync();
        var before = Assert.Single(await this.DocumentsAsync());

        // The administrator answers while the scan reads the edited file: after the scan took its snapshot of the rows.
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Completely new wording after the amendment"));
        await this.ScanAsync(_ => this.database.QueryAsync<int>(
            $"update kodex.documents set validity = 'withdrawn', validity_set_at = now(), validity_synced = true where id = '{before.Id}'; select 0").GetAwaiter().GetResult());

        var after = Assert.Single(await this.DocumentsAsync());
        Assert.Contains("amendment", await this.TextAsync(after));
        Assert.Equal(Document.Withdrawn, after.Validity);
        Assert.NotNull(after.ValiditySetAt);
        Assert.True(after.ValiditySynced);
    }

    [Fact]
    public async Task Edited_file_keeps_its_id_and_gets_new_text()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Old wording of the norm"));
        await this.ScanAsync();
        var before = Assert.Single(await this.DocumentsAsync());

        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Completely new wording after the amendment"));
        var summary = await this.ScanAsync();

        var after = Assert.Single(await this.DocumentsAsync());
        Assert.Equal(1, summary.Indexed);
        Assert.Equal(before.Id, after.Id);
        Assert.NotEqual(before.Sha256, after.Sha256);
        Assert.Contains("amendment", await this.TextAsync(after));
        Assert.DoesNotContain("Old", await this.TextAsync(after));
    }

    [Fact]
    public async Task Removed_file_becomes_missing_and_returns_with_the_same_id()
    {
        var pdf = LibraryFolder.Pdf("Text that comes and goes");
        this.folder.AddUnlisted("a.pdf", pdf);
        // A second file keeps the library non-empty, so the scan is not refused.
        this.folder.AddUnlisted("b.pdf", LibraryFolder.Pdf("Text that stays"));
        await this.ScanAsync();
        var before = (await this.DocumentsAsync())[0];

        File.Delete(Path.Combine(this.folder.Path, "a.pdf"));
        var removed = await this.ScanAsync();
        var missing = (await this.DocumentsAsync())[0];
        Assert.Equal(1, removed.Missing);
        Assert.Equal("missing", missing.Status);
        Assert.Equal(0, await this.PagesAsync(missing));

        this.folder.AddUnlisted("a.pdf", pdf);
        await this.ScanAsync();
        var back = (await this.DocumentsAsync())[0];
        Assert.Equal("indexed", back.Status);
        Assert.Equal(before.Id, back.Id);
        Assert.Equal(1, await this.PagesAsync(back));
    }

    [Fact]
    public async Task Unchanged_file_is_not_read_again()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        await this.ScanAsync();

        var summary = await this.ScanAsync();

        Assert.Equal(1, summary.Unchanged);
        Assert.Equal(0, summary.Indexed);
    }

    [Fact]
    public async Task Zip_entries_are_documents()
    {
        this.folder.AddUnlisted("pack.zip", LibraryFolder.Zip(("a.pdf", LibraryFolder.Pdf("Text of the first norm")), ("b.docx", LibraryFolder.Docx(["Text of the second norm"]))));

        var summary = await this.ScanAsync();

        var documents = await this.DocumentsAsync();
        Assert.Equal(2, summary.Indexed);
        Assert.Equal(["a.pdf", "b.docx"], documents.Select(d => d.Entry));
        Assert.All(documents, d => Assert.Equal("pack.zip", d.Path));
        Assert.Equal(["pdf", "docx"], documents.Select(d => d.Format));
        Assert.All(documents, d => Assert.Equal("indexed", d.Status));
        // Not "pack" twice: each is told apart by its own name, also when the next scan finds nothing changed.
        Assert.Equal(["a", "b"], documents.Select(d => d.Title));
        Assert.Equal(2, (await this.ScanAsync()).Unchanged);
        Assert.Equal(["a", "b"], (await this.DocumentsAsync()).Select(d => d.Title));
    }

    [Fact]
    public async Task Russian_names_in_a_zip_packed_by_windows_are_read()
    {
        var oem = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(866)!;
        this.folder.AddUnlisted("pack.zip", LibraryFolder.Zip(oem, ("Нормы/СП РК 1.01-1-2077 Первый.pdf", LibraryFolder.Pdf("Text of the first norm")), ("Нормы/МСН 1.01-2-2077.pdf", LibraryFolder.Pdf("Text of the second norm"))));

        await this.ScanAsync();

        var documents = await this.DocumentsAsync();
        Assert.Equal(["Нормы/МСН 1.01-2-2077.pdf", "Нормы/СП РК 1.01-1-2077 Первый.pdf"], documents.Select(d => d.Entry!).Order(StringComparer.Ordinal));
        Assert.Equal("СП РК 1.01-1-2077", documents.Single(d => d.Title == "Первый").Designation);
    }

    [Fact]
    public async Task A_cut_docx_in_a_zip_is_called_damaged_not_an_archive()
    {
        var cut = LibraryFolder.Zip(("word/document.xml", new byte[500]))[..^30];
        this.folder.AddUnlisted("pack.zip", LibraryFolder.Zip(("СП РК 1.01-1-2077.docx", cut), ("inner.zip", LibraryFolder.Zip(("a.txt", new byte[5])))));

        await this.ScanAsync();

        Assert.Equal(["archives inside archives are not unpacked", "the file is damaged"], (await this.DocumentsAsync()).Select(d => d.Reason!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Empty_library_changes_nothing()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        await this.ScanAsync();

        File.Delete(Path.Combine(this.folder.Path, "a.pdf"));
        var summary = await this.ScanAsync();

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.Equal("library-unavailable", summary.Error);
        Assert.Equal("indexed", document.Status);
        Assert.Equal(1, await this.PagesAsync(document));
    }

    [Fact]
    public async Task Missing_library_root_changes_nothing()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        await this.ScanAsync();

        // The mount is not there at all (moved away and back, so the folder can still be cleaned up).
        var away = this.folder.Path + "-away";
        Directory.Move(this.folder.Path, away);
        ScanSummary summary;
        try
        {
            summary = await this.ScanAsync();
        }
        finally
        {
            Directory.Move(away, this.folder.Path);
        }

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.Equal("library-unavailable", summary.Error);
        Assert.Equal("indexed", document.Status);
        Assert.Equal(1, await this.PagesAsync(document));
    }

    [Fact]
    public async Task A_corrected_sidecar_reaches_an_unchanged_file()
    {
        var sidecar = Path.Combine("МЧС", "a.pdf.json");
        this.folder.AddUnlisted(Path.Combine("МЧС", "a.pdf"), LibraryFolder.Pdf("Some text of a building norm"));
        this.folder.AddUnlisted(sidecar, """{"designation":"ГОСТ 1-2000","title":"Огнестойкость стен"}"""u8.ToArray());
        await this.ScanAsync();

        this.folder.AddUnlisted(sidecar, """{"designation":"ГОСТ 2-2010","title":"Звукоизоляция перегородок"}"""u8.ToArray());
        var summary = await this.ScanAsync();

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.Equal(1, summary.Unchanged);
        Assert.Equal("ГОСТ 2-2010", document.Designation);
        Assert.Equal("гост-2-2010", document.DesignationKey);
        Assert.Equal("Звукоизоляция перегородок", document.Title);
        Assert.Equal(1, await this.PagesAsync(document));
        Assert.Equal(1L, await this.database.QueryAsync<long>($"select count(*) from kodex.pages where document_id = '{document.Id}' and search @@ to_tsquery('russian', 'звукоизоляция')"));
        Assert.Equal(0L, await this.database.QueryAsync<long>($"select count(*) from kodex.pages where document_id = '{document.Id}' and search @@ to_tsquery('russian', 'огнестойкость')"));
    }

    [Fact]
    public async Task Unreadable_file_is_unsupported_and_the_scan_goes_on()
    {
        // Only Windows refuses to open a file someone holds with FileShare.None; elsewhere the lock is advisory.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "FileShare.None locks the file only on Windows");
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Readable text of a norm"));
        this.folder.AddUnlisted("locked.pdf", LibraryFolder.Pdf("Text nobody can read now"));

        ScanSummary summary;
        await using (new FileStream(Path.Combine(this.folder.Path, "locked.pdf"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            summary = await this.ScanAsync();
        }

        var documents = await this.DocumentsAsync();
        Assert.Null(summary.Error);
        Assert.Equal("indexed", documents[0].Status);
        Assert.Equal("unsupported", documents[1].Status);
        Assert.StartsWith("IOException: ", documents[1].Reason);

        // Once the copy is done the file is read on the next scan.
        await this.ScanAsync();
        Assert.Equal("indexed", (await this.DocumentsAsync())[1].Status);
    }

    [Fact]
    public async Task Sidecars_and_the_catalogue_are_not_documents()
    {
        this.folder.AddUnlisted(Path.Combine("МЧС", "ГОСТ 1.pdf"), LibraryFolder.Pdf("Some text of a building norm"));
        this.folder.AddUnlisted(Path.Combine("МЧС", "ГОСТ 1.pdf.json"), """{"title":"Заголовок"}"""u8.ToArray());
        this.folder.Seal();

        await this.ScanAsync();

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.Equal("Заголовок", document.Title);
    }

    [Fact]
    public async Task A_share_that_drops_mid_scan_leaves_the_rest_as_it_was()
    {
        foreach (var name in new[] { "a.pdf", "b.pdf", "c.zip" })
        {
            this.folder.AddUnlisted(name, name.EndsWith(".zip", StringComparison.Ordinal) ? LibraryFolder.Zip(("x.pdf", LibraryFolder.Pdf("Some text of a building norm in an archive"))) : LibraryFolder.Pdf($"Some text of a building norm in {name}"));
        }
        await this.ScanAsync();
        var before = await this.DocumentsAsync();

        // The share goes away once a.pdf is read.
        var away = this.folder.Path + "-away";
        ScanSummary summary;
        try
        {
            summary = await this.ScanAsync(relative =>
            {
                if (relative == "b.pdf")
                {
                    Directory.Move(this.folder.Path, away);
                }
            });
        }
        finally
        {
            Directory.Move(away, this.folder.Path);
        }

        var after = await this.DocumentsAsync();
        Assert.Equal("library-unavailable", summary.Error);
        Assert.Equal(1, summary.Unchanged);
        Assert.Equal(before.Select(d => (d.Id, d.Entry, d.Status, d.Size)), after.Select(d => (d.Id, d.Entry, d.Status, d.Size)));
        Assert.All(after, d => Assert.Equal("indexed", d.Status));
        foreach (var document in after)
        {
            Assert.Equal(1, await this.PagesAsync(document));
        }
    }

    [Fact]
    public async Task A_library_root_the_service_cannot_read_is_unavailable()
    {
        // Windows ACLs here; a root user on Linux reads anything, so a mode change would prove nothing.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the root is made unreadable with a Windows ACL");
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        if (OperatingSystem.IsWindows())
        {
            var directory = new DirectoryInfo(this.folder.Path);
            var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
            var security = directory.GetAccessControl();
            security.AddAccessRule(deny);
            directory.SetAccessControl(security);
            ScanSummary summary;
            try
            {
                summary = await this.ScanAsync();
            }
            finally
            {
                security.RemoveAccessRule(deny);
                directory.SetAccessControl(security);
            }

            Assert.Equal("library-unavailable", summary.Error);
            Assert.Empty(await this.DocumentsAsync());
        }
    }

    [Fact]
    public async Task A_file_name_over_255_bytes_is_indexed()
    {
        // 140 Cyrillic letters are 280 bytes of UTF-8: NTFS takes the name (255 UTF-16 units), Linux would not (255 bytes).
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only NTFS takes a name over 255 bytes");
        var name = new string('Ж', 140) + ".pdf";
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        this.folder.AddUnlisted(name, LibraryFolder.Pdf("Text of a norm with a very long name"));

        var summary = await this.ScanAsync();

        Assert.Null(summary.Error);
        Assert.Empty(summary.Unlisted);
        Assert.Equal(["a.pdf", name], (await this.DocumentsAsync()).Select(d => d.Path));
        Assert.All(await this.DocumentsAsync(), d => Assert.Equal("indexed", d.Status));
    }

    [Fact]
    public async Task A_link_to_a_folder_is_not_followed()
    {
        // A loop link in a share would make the paths grow until the OS refuses them, so a linked folder is not walked.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the link is made as a Windows junction");
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        var outside = Directory.CreateTempSubdirectory("kodex-linked-");
        var link = Path.Combine(this.folder.Path, "linked");
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(outside.FullName, "b.pdf"), LibraryFolder.Pdf("Text of a norm behind a link"), TestContext.Current.CancellationToken);
            using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside.FullName}\"") { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            await mklink.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.SkipUnless(mklink.ExitCode == 0 && Directory.Exists(link), "this machine refuses to make a junction");

            var summary = await this.ScanAsync();

            Assert.Null(summary.Error);
            Assert.Equal(["a.pdf"], (await this.DocumentsAsync()).Select(d => d.Path));
        }
        finally
        {
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Deletions_in_listed_folders_are_missing_while_another_folder_is_unlisted()
    {
        foreach (var name in new[] { "gone.pdf", "А/gone.pdf", "А/c.pdf", "Б/kept.pdf", "В/kept.pdf" })
        {
            this.folder.AddUnlisted(name, LibraryFolder.Pdf($"Some text of a building norm in file {name.Length}"));
        }
        await this.ScanAsync();
        File.Delete(Path.Combine(this.folder.Path, "gone.pdf"));
        File.Delete(Path.Combine(this.folder.Path, "А", "gone.pdf"));

        // As Linux at a name over 255 bytes: the root breaks off before "Б" (after its child "А", listed to the end), "В" at once.
        var summary = await this.ScanAsync(listing: (folder, entries) => folder.Name switch
        {
            "В" => Broken([]),
            _ when Path.GetRelativePath(this.folder.Path, folder.FullName) == "." => Broken(entries.Where(e => e.Name != "Б")),
            _ => entries,
        });

        Assert.Null(summary.Error);
        Assert.Equal([".", "В"], summary.Unlisted);
        // "А" was listed to the end, so its deletion counts; the root's own deletion is unknown, like what "Б" and "В" hold.
        Assert.Equal(1, summary.Missing);
        var status = (await this.DocumentsAsync()).ToDictionary(d => d.Path, d => d.Status);
        Assert.Equal("missing", status["А/gone.pdf"]);
        Assert.Equal("indexed", status["gone.pdf"]);
        Assert.Equal("indexed", status["А/c.pdf"]);
        Assert.Equal("indexed", status["Б/kept.pdf"]);
        Assert.Equal("indexed", status["В/kept.pdf"]);

        static IEnumerable<FileSystemInfo> Broken(IEnumerable<FileSystemInfo> before)
        {
            foreach (var entry in before)
            {
                yield return entry;
            }
            throw new IOException("Input/output error");
        }
    }

    [Fact]
    public async Task An_unreadable_sidecar_or_catalogue_does_not_stop_the_scan()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "FileShare.None locks the file only on Windows");
        this.folder.Add(LibraryFolder.Sp, 10, 1, "СП РК 1", "Каталожное название", "a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        this.folder.AddUnlisted("ГОСТ 2-2000 Название из имени.pdf", LibraryFolder.Pdf("Some text of another building norm"));
        this.folder.AddUnlisted("ГОСТ 2-2000 Название из имени.pdf.json", """{"title":"Из сайдкара"}"""u8.ToArray());
        this.folder.Seal();

        ScanSummary summary;
        await using (new FileStream(Path.Combine(this.folder.Path, "_meta", "manifest.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        await using (new FileStream(Path.Combine(this.folder.Path, "ГОСТ 2-2000 Название из имени.pdf.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            summary = await this.ScanAsync();
        }

        // Read as if there were no catalogue and no sidecar: the names give designation and title.
        Assert.Null(summary.Error);
        Assert.Equal(2, summary.Indexed);
        var documents = await this.DocumentsAsync();
        Assert.Equal("a", documents.Single(d => d.Path.EndsWith("a.pdf", StringComparison.Ordinal)).Title);
        Assert.Equal("Название из имени", documents.Single(d => d.Path.StartsWith("ГОСТ", StringComparison.Ordinal)).Title);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_listed_keeps_its_documents_and_the_scan_goes_on()
    {
        // Under Linux a name over 255 bytes (from an NTFS share) breaks the listing of its folder with an I/O error;
        // a folder the service may not list breaks the same way, and only that one can be made on Windows.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the folder is made unlistable with a Windows ACL");
        this.folder.AddUnlisted(Path.Combine("МЧС", "b.pdf"), LibraryFolder.Pdf("Text of a norm in a folder"));
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        await this.ScanAsync();
        var before = await this.DocumentsAsync();
        this.folder.AddUnlisted("c.pdf", LibraryFolder.Pdf("Some text of a building norm added later"));

        if (OperatingSystem.IsWindows())
        {
            var directory = new DirectoryInfo(Path.Combine(this.folder.Path, "МЧС"));
            var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
            var security = directory.GetAccessControl();
            security.AddAccessRule(deny);
            directory.SetAccessControl(security);
            ScanSummary summary;
            try
            {
                summary = await this.ScanAsync();
            }
            finally
            {
                security.RemoveAccessRule(deny);
                directory.SetAccessControl(security);
            }

            var after = await this.DocumentsAsync();
            Assert.Null(summary.Error);
            Assert.Equal(0, summary.Missing);
            Assert.Equal(["МЧС"], summary.Unlisted);
            Assert.Equal(["a.pdf", "c.pdf", "МЧС/b.pdf"], after.Select(d => d.Path));
            Assert.All(after, d => Assert.Equal("indexed", d.Status));
            var kept = after.Single(d => d.Path == "МЧС/b.pdf");
            Assert.Equal(before.Single(d => d.Path == "МЧС/b.pdf").Id, kept.Id);
            Assert.Equal(1, await this.PagesAsync(kept));
        }
    }

    [Fact]
    public async Task Metadata_the_database_or_json_cannot_hold_does_not_stop_the_scan()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        this.folder.AddUnlisted("a.pdf.json", """{"title":"Огнестойкость\u0000 стен"}"""u8.ToArray());
        this.folder.AddUnlisted("b.pdf", LibraryFolder.Pdf("Some text of another building norm"));
        this.folder.AddUnlisted("b.pdf.json", """{"title":"\ud800"}"""u8.ToArray());

        var summary = await this.ScanAsync();

        Assert.Null(summary.Error);
        Assert.Equal(["Огнестойкость стен", "b"], (await this.DocumentsAsync()).Select(d => d.Title));
    }

    [Fact]
    public async Task A_row_the_database_refuses_is_skipped_and_the_scan_goes_on()
    {
        this.folder.AddUnlisted("a.zip", LibraryFolder.Zip(
            ("bad\0.pdf", LibraryFolder.Pdf("Text of a norm under a bad name")),
            ("bad\0.pdf", LibraryFolder.Pdf("Text of a norm under the same bad name")),
            ("good.pdf", LibraryFolder.Pdf("Text of a norm under a good name"))));
        this.folder.AddUnlisted("b.pdf", LibraryFolder.Pdf("Some text of a building norm"));

        var summary = await this.ScanAsync();

        Assert.Null(summary.Error);
        Assert.Equal(2, summary.Indexed);
        Assert.Equal(2, summary.Unsupported);
        Assert.Equal([("a.zip", "good.pdf"), ("b.pdf", null)], (await this.DocumentsAsync()).Select(d => (d.Path, d.Entry)));
    }

    [Fact]
    public async Task An_archive_that_cannot_be_opened_keeps_its_entries()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "FileShare.None locks the file only on Windows");
        this.folder.AddUnlisted("a.zip", LibraryFolder.Zip(("x.pdf", LibraryFolder.Pdf("First wording of a building norm")), ("y.pdf", LibraryFolder.Pdf("Second file of a building norm"))));
        await this.ScanAsync();
        var before = await this.DocumentsAsync();

        this.folder.AddUnlisted("a.zip", LibraryFolder.Zip(("x.pdf", LibraryFolder.Pdf("Amended wording of a building norm")), ("y.pdf", LibraryFolder.Pdf("Second file of a building norm"))));
        ScanSummary summary;
        await using (new FileStream(Path.Combine(this.folder.Path, "a.zip"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            summary = await this.ScanAsync();
        }

        // No row for the archive itself, and the entries are neither missing nor changed.
        Assert.Null(summary.Error);
        Assert.Equal(before.Select(d => (d.Id, d.Entry, d.Status, d.Size)), (await this.DocumentsAsync()).Select(d => (d.Id, d.Entry, d.Status, d.Size)));

        await this.ScanAsync();
        var after = await this.DocumentsAsync();
        Assert.Equal(2, after.Count);
        Assert.Contains("Amended", await this.TextAsync(after[0]));
    }

    // A recognizer that reads every scan as these pages.
    private static Func<string, Action<int, int>?, CancellationToken, Task<Extraction>> Reads(params string[] pages) =>
        (_, page, _) =>
        {
            page?.Invoke(1, pages.Length);
            return Task.FromResult(new Extraction(Extraction.Indexed, pages));
        };

    private Task<long> FoundAsync(Document document, string word) =>
        this.database.QueryAsync<long>($"select count(*) from kodex.pages where document_id = '{document.Id}' and search @@ plainto_tsquery('russian', '{word}')");

    [Fact]
    public async Task Scan_RecognizesScans_AfterTextDocuments()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        this.folder.AddUnlisted("b.pdf", LibraryFolder.Pdf("", ""));
        this.folder.AddUnlisted("c.pdf", LibraryFolder.Pdf("Other text of a building norm"));
        var calls = new List<string>();

        var summary = await this.ScanAsync(
            reading: relative => calls.Add(relative),
            recognize: (pdf, page, cancellationToken) =>
            {
                calls.Add("ocr " + Path.GetFileName(pdf));
                return Reads("Кладка стен из кирпича", "Армирование кладки сетками")(pdf, page, cancellationToken);
            });

        Assert.Equal(["a.pdf", "b.pdf", "c.pdf", "ocr b.pdf"], calls);
        Assert.Equal(1, summary.Recognized);
        Assert.Equal(0, summary.Unrecognized);
        var scan = (await this.DocumentsAsync())[1];
        Assert.Equal(Document.Indexed, scan.Status);
        Assert.Equal(Document.OcrDone, scan.Ocr);
        Assert.Null(scan.Reason);
        Assert.Equal(2, scan.PageCount);
        Assert.Equal(2, await this.PagesAsync(scan));
        Assert.Equal(1L, await this.FoundAsync(scan, "армирование"));
        // The text documents are read the usual way and never marked.
        Assert.All((await this.DocumentsAsync()).Where(d => d.Id != scan.Id), d => Assert.Null(d.Ocr));
    }

    [Theory]
    [InlineData(Ocr.NoText)]
    [InlineData(Ocr.TimedOut)]
    public async Task Scan_FailedRecognition_IsNotRetried(string reason)
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf(""));
        var calls = 0;
        Func<string, Action<int, int>?, CancellationToken, Task<Extraction>> nothing = (_, _, _) =>
        {
            calls++;
            return Task.FromResult(Extraction.Refused(Extraction.Scan, reason));
        };

        var summary = await this.ScanAsync(recognize: nothing);
        await this.ScanAsync(recognize: nothing);

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.Equal(1, calls);
        Assert.Equal(1, summary.Unrecognized);
        Assert.Equal(Document.Scan, document.Status);
        Assert.Equal(Document.OcrFailed, document.Ocr);
        Assert.Equal(reason, document.Reason);
        Assert.Equal(0, document.PageCount);
    }

    [Fact]
    public async Task Scan_ProgramFailure_IsTriedAgain()
    {
        // pdftoppm lost the file on the share between two pages: nothing is known about the file itself.
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf(""));
        var calls = 0;
        Func<string, Action<int, int>?, CancellationToken, Task<Extraction>> broken = (_, _, _) =>
        {
            calls++;
            return Task.FromResult(Extraction.Refused(Extraction.Scan, "ocr: I/O Error: Couldn't open file"));
        };

        var summary = await this.ScanAsync(recognize: broken);
        var document = Assert.Single(await this.DocumentsAsync());
        Assert.Equal((0, 0), (summary.Recognized, summary.Unrecognized));
        Assert.Equal((Document.Scan, (string?)null, "ocr: I/O Error: Couldn't open file"), (document.Status, document.Ocr, document.Reason));

        await this.ScanAsync(recognize: broken);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Scan_ChangedFile_IsRecognizedAgain()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf(""));
        await this.ScanAsync(recognize: (_, _, _) => Task.FromResult(Extraction.Refused(Extraction.Scan, "ocr: no text")));
        var before = Assert.Single(await this.DocumentsAsync());
        Assert.Equal(Document.OcrFailed, before.Ocr);

        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("", ""));
        var seen = "";
        await this.ScanAsync(recognize: async (pdf, page, cancellationToken) =>
        {
            // The first pass read the changed file from scratch: it is a scan nobody tried yet.
            seen = await this.database.QueryAsync<string>($"select coalesce(ocr, 'untried') from kodex.documents where id = '{before.Id}'");
            return await Reads("Новая редакция: кладка стен")(pdf, page, cancellationToken);
        });

        var after = Assert.Single(await this.DocumentsAsync());
        Assert.Equal("untried", seen);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(Document.Indexed, after.Status);
        Assert.Equal(Document.OcrDone, after.Ocr);
        Assert.Equal(1L, await this.FoundAsync(after, "редакция"));
    }

    [Fact]
    public async Task Scan_NoTools_LeavesScansAlone()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf(""));
        await using var scope = this.app.Services.CreateAsyncScope();
        var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();
        var called = false;
        scanner.CanRecognize = () => false;
        scanner.Recognize = (_, _, _) =>
        {
            called = true;
            return Task.FromResult(new Extraction(Extraction.Indexed, ["text"]));
        };

        var summary = await scanner.RunAsync(TestContext.Current.CancellationToken);

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.False(called);
        Assert.Equal(0, summary.Recognized + summary.Unrecognized);
        Assert.Equal(Document.Scan, document.Status);
        Assert.Equal("no text layer", document.Reason);
        Assert.Null(document.Ocr);
    }

    [Fact]
    public async Task Scan_Cancelled_LeavesDocumentUntried()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf(""));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        // The stop comes out of the recognizer (the program is killed); the scan's own token is left alone, so a scanner that
        // caught it as a failure would go on and write a reason instead of stopping.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => this.ScanAsync(
            recognize: (_, page, _) =>
            {
                page?.Invoke(1, 3);
                throw new OperationCanceledException();
            },
            cancellation: stop.Token));

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.Equal(Document.Scan, document.Status);
        Assert.Equal("no text layer", document.Reason);
        Assert.Null(document.Ocr);
        Assert.Equal(0, await this.PagesAsync(document));
    }

    [Fact]
    public async Task Scan_Recognition_KeepsValidity()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf(""));

        await this.ScanAsync(recognize: async (pdf, page, cancellationToken) =>
        {
            // The administrator answers while the scan is being recognized, after the scanner read the row.
            await this.database.QueryAsync<int>("update kodex.documents set validity = 'withdrawn', validity_set_at = now(); select 0");
            return await Reads("Распознанный текст нормы")(pdf, page, cancellationToken);
        });

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.Equal(Document.OcrDone, document.Ocr);
        Assert.Equal(Document.Withdrawn, document.Validity);
        Assert.NotNull(document.ValiditySetAt);
    }

    [Fact]
    public async Task Scan_RecognizesArchiveEntry()
    {
        this.folder.AddUnlisted("pack.zip", LibraryFolder.Zip(("x.pdf", LibraryFolder.Pdf("")), ("y.pdf", LibraryFolder.Pdf("Text of the second norm"))));
        await this.ScanAsync();
        var before = (await this.DocumentsAsync())[0];
        Assert.Equal(Document.Scan, before.Status);
        string? format = null;
        var copy = "";

        var summary = await this.ScanAsync(recognize: (pdf, page, cancellationToken) =>
        {
            // A temporary copy of the entry: the library is read-only.
            copy = pdf;
            format = TextExtraction.Detect(pdf);
            return Reads("Текст из архива: кладка стен")(pdf, page, cancellationToken);
        });

        var after = (await this.DocumentsAsync())[0];
        Assert.Equal(1, summary.Recognized);
        Assert.Equal(TextExtraction.Pdf, format);
        Assert.Equal((before.Id, "pack.zip", "x.pdf"), (after.Id, after.Path, after.Entry));
        Assert.Equal(Document.Indexed, after.Status);
        Assert.Equal(Document.OcrDone, after.Ocr);
        Assert.Equal(1L, await this.FoundAsync(after, "архива"));
        Assert.False(File.Exists(copy));
    }

    [Fact]
    public async Task Scan_MissingScan_IsNotRecognized()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        this.folder.AddUnlisted("b.pdf", LibraryFolder.Pdf(""));
        await this.ScanAsync();

        File.Delete(Path.Combine(this.folder.Path, "b.pdf"));
        var called = false;
        await this.ScanAsync(recognize: (pdf, page, cancellationToken) =>
        {
            called = true;
            return Reads("text")(pdf, page, cancellationToken);
        });

        Assert.False(called);
        var gone = (await this.DocumentsAsync())[1];
        Assert.Equal(Document.Missing, gone.Status);
        Assert.Null(gone.Ocr);
    }

    [Fact]
    public async Task Scan_RecognitionThrows_LeavesUntried_AndGoesOn()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf(""));
        this.folder.AddUnlisted("b.pdf", LibraryFolder.Pdf("", ""));
        var calls = 0;

        var summary = await this.ScanAsync(recognize: (pdf, page, cancellationToken) =>
            ++calls == 1 ? throw new IOException("No space left on device") : Reads("Распознанный текст нормы")(pdf, page, cancellationToken));

        var documents = await this.DocumentsAsync();
        Assert.Equal((1, 0), (summary.Recognized, summary.Unrecognized));
        Assert.Equal((Document.Scan, (string?)null), (documents[0].Status, documents[0].Ocr));
        Assert.Equal("ocr: IOException: No space left on device", documents[0].Reason);
        Assert.Equal((Document.Indexed, Document.OcrDone), (documents[1].Status, documents[1].Ocr));

        // The next scan tries it again.
        await this.ScanAsync(recognize: Reads("Распознанный текст нормы"));
        Assert.Equal(Document.OcrDone, (await this.DocumentsAsync())[0].Ocr);
    }

    [Fact]
    public async Task Scan_ArchiveThatNoLongerOpens_IsTriedAgain()
    {
        this.folder.AddUnlisted("a.zip", LibraryFolder.Zip(("x.pdf", LibraryFolder.Pdf(""))));
        this.folder.AddUnlisted("b.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        var archive = Path.Combine(this.folder.Path, "a.zip");
        var good = File.ReadAllBytes(archive);
        var called = false;

        // The archive is read, then overwritten before the scans are recognized.
        await this.ScanAsync(
            reading: relative =>
            {
                if (relative == "b.pdf")
                {
                    File.WriteAllBytes(archive, new byte[100]);
                }
            },
            recognize: (_, _, _) =>
            {
                called = true;
                return Task.FromResult(new Extraction(Extraction.Indexed, ["text"]));
            });

        var entry = (await this.DocumentsAsync())[0];
        Assert.False(called);
        Assert.Equal((Document.Scan, (string?)null), (entry.Status, entry.Ocr));
        Assert.StartsWith("ocr: InvalidDataException: ", entry.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Scan_LibraryGoneMidway_IsUnavailable_AndLeavesTheRest()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf(""));
        this.folder.AddUnlisted("b.pdf", LibraryFolder.Pdf("", ""));
        var away = this.folder.Path + "-away";
        var calls = 0;
        ScanSummary summary;
        try
        {
            summary = await this.ScanAsync(recognize: (_, _, _) =>
            {
                calls++;
                Directory.Move(this.folder.Path, away);
                throw new IOException("The network path was not found");
            });
        }
        finally
        {
            Directory.Move(away, this.folder.Path);
        }

        Assert.Equal(LibraryScanner.Unavailable, summary.Error);
        Assert.Equal(1, calls);
        Assert.All(await this.DocumentsAsync(), d => Assert.Equal((Document.Scan, "no text layer", (string?)null), (d.Status, d.Reason, d.Ocr)));
    }

    [Fact]
    public async Task Scan_InPartlyListedFolder_IsRecognized()
    {
        // The listing of the root breaks off after a.pdf, as Linux does at a name over 255 bytes: a.pdf was read all the same.
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf(""));
        this.folder.AddUnlisted("b.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        await this.ScanAsync();

        var summary = await this.ScanAsync(
            listing: (folder, entries) => Path.GetRelativePath(this.folder.Path, folder.FullName) == "." ? Broken(entries.Where(e => e.Name == "a.pdf")) : entries,
            recognize: Reads("Распознанный текст нормы"));

        Assert.Equal(["."], summary.Unlisted);
        Assert.Equal(1, summary.Recognized);
        Assert.Equal(Document.OcrDone, (await this.DocumentsAsync())[0].Ocr);

        static IEnumerable<FileSystemInfo> Broken(IEnumerable<FileSystemInfo> before)
        {
            foreach (var entry in before)
            {
                yield return entry;
            }
            throw new IOException("Input/output error");
        }
    }

    [Fact]
    public async Task Scan_KeptEntriesOfALockedArchive_AreNotRecognized()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "FileShare.None locks the file only on Windows");
        this.folder.AddUnlisted("a.zip", LibraryFolder.Zip(("x.pdf", LibraryFolder.Pdf(""))));
        await this.ScanAsync();

        this.folder.AddUnlisted("a.zip", LibraryFolder.Zip(("x.pdf", LibraryFolder.Pdf("", ""))));
        var called = false;
        await using (new FileStream(Path.Combine(this.folder.Path, "a.zip"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await this.ScanAsync(recognize: (_, _, _) =>
            {
                called = true;
                return Task.FromResult(new Extraction(Extraction.Indexed, ["text"]));
            });
        }

        Assert.False(called);
        Assert.Null(Assert.Single(await this.DocumentsAsync()).Ocr);
    }

    private Task<long> PassagesAsync(Document document) =>
        this.database.QueryAsync<long>($"select count(*) from kodex.passages where document_id = '{document.Id}'");

    private Task<string> PassageTextAsync(Document document) =>
        this.database.QueryAsync<string>($"select coalesce(string_agg(text, ' ' order by page, number), '') from kodex.passages where document_id = '{document.Id}'");

    [Fact]
    public async Task Scan_EmbedsIndexedDocuments_AfterRecognition()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm", "Second page of it"));
        this.folder.AddUnlisted("b.pdf", LibraryFolder.Pdf(""));
        this.folder.AddUnlisted("c.pdf", LibraryFolder.Pdf("Other text of a building norm"));
        this.folder.AddUnlisted("d.pdf", LibraryFolder.Pdf("", ""));
        var calls = new List<string>();
        var progress = new List<(bool, string?, int, int)>();
        var state = this.app.Services.GetRequiredService<ScanState>();

        var summary = await this.ScanAsync(
            reading: relative => calls.Add(relative),
            recognize: (pdf, page, cancellationToken) =>
            {
                calls.Add("ocr");
                // d.pdf stays a scan: it is not embedded.
                return calls.Count(c => c == "ocr") == 1 ? Reads("Кладка стен из кирпича")(pdf, page, cancellationToken) : Task.FromResult(Extraction.Refused(Extraction.Scan, Ocr.NoText));
            },
            embed: texts =>
            {
                calls.Add("embed " + texts[0]);
                progress.Add((state.Embedding, state.Current, state.Page, state.Pages));
                return Meaning.Of(texts);
            });

        Assert.Equal(["a.pdf", "b.pdf", "c.pdf", "d.pdf", "ocr", "ocr", "embed Some text of a building norm", "embed Кладка стен из кирпича", "embed Other text of a building norm"], calls);
        Assert.Equal([(true, "a.pdf", 1, 3), (true, "b.pdf", 2, 3), (true, "c.pdf", 3, 3)], progress);
        Assert.Equal(3, summary.Embedded);
        Assert.False(state.Embedding);
        var documents = await this.DocumentsAsync();
        Assert.Equal([Embeddings.Model, Embeddings.Model, Embeddings.Model, null], documents.Select(d => d.EmbeddingModel));
        Assert.Equal(2, await this.PassagesAsync(documents[0]));
        Assert.Equal("Some text of a building norm Second page of it", await this.PassageTextAsync(documents[0]));
        Assert.Equal(1, await this.PassagesAsync(documents[1]));
        Assert.Equal(0, await this.PassagesAsync(documents[3]));
        Assert.Equal(1L, await this.database.QueryAsync<long>($"select count(*) from kodex.passages where document_id = '{documents[0].Id}' and page = 2 and number = 1 and vector_dims(embedding) = 384"));
    }

    [Fact]
    public async Task Scan_EmbedsInBatchesOf16()
    {
        this.folder.AddUnlisted("a.html", LibraryFolder.Html(Enumerable.Range(1, 40).Select(n => $"Абзац {n} " + string.Join(" ", Enumerable.Repeat("текст", 150)))));
        var batches = new List<int>();

        await this.ScanAsync(embed: texts =>
        {
            batches.Add(texts.Count);
            return Meaning.Of(texts);
        });

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.True(batches.Count > 1);
        Assert.All(batches, b => Assert.InRange(b, 1, 16));
        Assert.Equal(batches.Sum(), await this.PassagesAsync(document));
    }

    [Fact]
    public async Task Scan_EmbeddedDocument_IsNotEmbeddedAgain()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        var calls = 0;
        Func<IReadOnlyList<string>, float[][]> embed = texts =>
        {
            calls++;
            return Meaning.Of(texts);
        };

        await this.ScanAsync(embed: embed);
        var summary = await this.ScanAsync(embed: embed);

        Assert.Equal(1, calls);
        Assert.Equal(0, summary.Embedded);
        Assert.Equal(1, await this.PassagesAsync(Assert.Single(await this.DocumentsAsync())));
    }

    [Fact]
    public async Task Scan_ChangedFile_IsEmbeddedAgain()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Old wording of the norm", "Old second page"));
        await this.ScanAsync(embed: Meaning.Of);
        var seen = "";

        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("New wording after the amendment"));
        var summary = await this.ScanAsync(embed: texts =>
        {
            // The first phase dropped the old passages with the old pages.
            seen = this.PassageTextAsync(Assert.Single(this.DocumentsAsync().GetAwaiter().GetResult())).GetAwaiter().GetResult();
            return Meaning.Of(texts);
        });

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.Equal("", seen);
        Assert.Equal(1, summary.Embedded);
        Assert.Equal(Embeddings.Model, document.EmbeddingModel);
        Assert.Equal("New wording after the amendment", await this.PassageTextAsync(document));
    }

    [Fact]
    public async Task Scan_OtherModel_IsEmbeddedAgain()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        await this.ScanAsync(embed: Meaning.Of);
        await this.database.QueryAsync<int>("update kodex.documents set embedding_model = 'multilingual-e5-tiny'; select 0");
        var calls = 0;

        var summary = await this.ScanAsync(embed: texts =>
        {
            calls++;
            return Meaning.Of(texts);
        });

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.Equal((1, 1), (calls, summary.Embedded));
        Assert.Equal(Embeddings.Model, document.EmbeddingModel);
        Assert.Equal(1, await this.PassagesAsync(document));
    }

    [Fact]
    public async Task Scan_NoModel_SkipsPhase()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Reinforcement of masonry with meshes"));
        await using var scope = this.app.Services.CreateAsyncScope();
        var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();
        var called = false;
        scanner.CanRecognize = () => false;
        scanner.CanEmbed = () => false;
        scanner.Embed = texts =>
        {
            called = true;
            return Meaning.Of(texts);
        };

        var summary = await scanner.RunAsync(TestContext.Current.CancellationToken);

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.False(called);
        Assert.Equal(0, summary.Embedded);
        Assert.Equal((Document.Indexed, (string?)null), (document.Status, document.EmbeddingModel));
        Assert.Equal(0, await this.PassagesAsync(document));
        Assert.Equal(1L, await this.FoundAsync(document, "reinforcement"));
    }

    [Fact]
    public async Task Scan_EmbedCancelled_LeavesDocumentAsWas()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        await this.ScanAsync(embed: Meaning.Of);
        await this.database.QueryAsync<int>("update kodex.documents set embedding_model = 'multilingual-e5-tiny'; select 0");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => this.ScanAsync(embed: _ => throw new OperationCanceledException()));

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.Equal("multilingual-e5-tiny", document.EmbeddingModel);
        Assert.Equal("Some text of a building norm", await this.PassageTextAsync(document));
    }

    [Fact]
    public async Task Scan_EmbedThrows_GoesOn()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        this.folder.AddUnlisted("b.pdf", LibraryFolder.Pdf("Other text of a building norm"));
        var calls = 0;
        Func<IReadOnlyList<string>, float[][]> embed = texts => ++calls == 1 ? throw new InvalidOperationException("the model failed") : Meaning.Of(texts);

        var summary = await this.ScanAsync(embed: embed);

        var documents = await this.DocumentsAsync();
        Assert.Equal(1, summary.Embedded);
        Assert.Equal(((string?)null, Embeddings.Model), (documents[0].EmbeddingModel, documents[1].EmbeddingModel));
        Assert.Equal(0, await this.PassagesAsync(documents[0]));
        Assert.Equal(1, await this.PassagesAsync(documents[1]));

        // The next scan tries it again.
        Assert.Equal(1, (await this.ScanAsync(embed: embed)).Embedded);
        Assert.Equal(Embeddings.Model, (await this.DocumentsAsync())[0].EmbeddingModel);
    }

    [Fact]
    public async Task Scan_Embedding_KeepsValidity()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));

        await this.ScanAsync(embed: texts =>
        {
            // The administrator answers while the document is being embedded, after the scanner read the row.
            this.database.QueryAsync<int>("update kodex.documents set validity = 'withdrawn', validity_set_at = now(); select 0").GetAwaiter().GetResult();
            return Meaning.Of(texts);
        });

        var document = Assert.Single(await this.DocumentsAsync());
        Assert.Equal(Embeddings.Model, document.EmbeddingModel);
        Assert.Equal(Document.Withdrawn, document.Validity);
        Assert.NotNull(document.ValiditySetAt);
    }

    [Fact]
    public async Task Scan_MissingDocument_LosesPassages()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        this.folder.AddUnlisted("b.pdf", LibraryFolder.Pdf("Other text of a building norm"));
        await this.ScanAsync(embed: Meaning.Of);

        File.Delete(Path.Combine(this.folder.Path, "b.pdf"));
        await this.ScanAsync(embed: Meaning.Of);

        var gone = (await this.DocumentsAsync())[1];
        Assert.Equal(Document.Missing, gone.Status);
        Assert.Null(gone.EmbeddingModel);
        Assert.Equal(0, await this.PassagesAsync(gone));
    }

    [Fact]
    public async Task Scan_Embedding_GivesWayAfterItsBudget_AndTheNextScanGoesOn()
    {
        this.folder.AddUnlisted("a.pdf", LibraryFolder.Pdf("Some text of a building norm"));
        this.folder.AddUnlisted("b.pdf", LibraryFolder.Pdf("Other text of a building norm"));
        this.folder.AddUnlisted("c.pdf", LibraryFolder.Pdf("Third text of a building norm"));
        var clock = new Clock();
        await using var app = this.database.App(services => services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock)), new() { ["Kodex:Library"] = this.folder.Path });
        var calls = 0;
        async Task<ScanSummary> ScanAsync()
        {
            await using var scope = app.Services.CreateAsyncScope();
            var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();
            scanner.CanRecognize = () => false;
            scanner.CanEmbed = () => true;
            scanner.Embed = texts =>
            {
                // Each document takes 20 minutes: the second ends past the budget, and a document is never cut.
                calls++;
                clock.Now += TimeSpan.FromMinutes(20);
                return Meaning.Of(texts);
            };
            return await scanner.RunAsync(TestContext.Current.CancellationToken);
        }

        var first = await ScanAsync();
        var second = await ScanAsync();

        Assert.Equal((2, 1, 3), (first.Embedded, second.Embedded, calls));
        Assert.All(await this.DocumentsAsync(), d => Assert.Equal(Embeddings.Model, d.EmbeddingModel));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => this.Now;
    }
}

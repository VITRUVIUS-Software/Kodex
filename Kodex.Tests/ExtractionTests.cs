using Kodex.Library;
using Kodex.Tests.Testing;

namespace Kodex.Tests;

public sealed class ExtractionTests : IDisposable
{
    private readonly LibraryFolder folder = new();

    public void Dispose() => this.folder.Dispose();

    private string Put(string relative, byte[] content)
    {
        this.folder.AddUnlisted(relative, content);
        return Path.Combine(this.folder.Path, relative);
    }

    [Fact]
    public void Pdf_with_text_is_read_page_by_page()
    {
        var path = this.Put("a.pdf", LibraryFolder.Pdf("Fire safety of buildings", "Second page about evacuation routes"));
        var result = TextExtraction.Pages(path);

        Assert.Equal("indexed", result.Status);
        Assert.Equal(2, result.Pages.Count);
        Assert.Contains("evacuation", result.Pages[1]);
    }

    [Fact]
    public void A_pdf_without_text_is_a_scan()
    {
        var result = TextExtraction.Pages(this.Put("s.pdf", LibraryFolder.Pdf("", "", "ab")));

        Assert.Equal("scan", result.Status);
        Assert.Empty(result.Pages);
    }

    [Fact]
    public void Docx_and_html_are_split_into_parts()
    {
        var paragraphs = Enumerable.Range(0, 10).Select(i => $"Параграф {i} " + new string('а', 900) + " бетон").ToList();
        foreach (var (name, bytes) in new[] { ("d.docx", LibraryFolder.Docx(paragraphs)), ("h.html", LibraryFolder.Html(paragraphs)) })
        {
            var result = TextExtraction.Pages(this.Put(name, bytes));

            // 10 paragraphs of ~900 characters: about 3 per part, never a part far over 3000.
            Assert.Equal("indexed", result.Status);
            Assert.InRange(result.Pages.Count, 3, 5);
            Assert.All(result.Pages, page => Assert.True(page.Length <= 4000));
        }
    }

    [Fact]
    public void Format_is_detected_by_the_first_bytes()
    {
        Assert.Equal(TextExtraction.Pdf, TextExtraction.Detect(this.Put("x.bin", LibraryFolder.Pdf("t"))));
        Assert.Equal(TextExtraction.Docx, TextExtraction.Detect(this.Put("y.bin", LibraryFolder.Docx(["t"]))));
        Assert.Equal(TextExtraction.Zip, TextExtraction.Detect(this.Put("z.bin", LibraryFolder.Zip(("a.txt", [1])))));
        Assert.Equal(TextExtraction.Rar, TextExtraction.Detect(this.Put("r.bin", [.. "Rar!\u001a\a\u0001\0"u8])));
    }

    [Fact]
    public void Rar_and_broken_files_are_unsupported_with_a_reason()
    {
        var rar = TextExtraction.Pages(this.Put("r.rar", [.. "Rar!\u001a\a\u0001\0"u8, .. Guid.NewGuid().ToByteArray()]));
        var broken = TextExtraction.Pages(this.Put("b.pdf", [.. "%PDF-1.4 not really"u8, .. Guid.NewGuid().ToByteArray()]));

        Assert.Equal("unsupported", rar.Status);
        Assert.Contains("RAR", rar.Reason);
        Assert.Equal("unsupported", broken.Status);
        Assert.NotNull(broken.Reason);
    }

    [Fact]
    public void Metadata_comes_from_manifest_and_get_json()
    {
        this.folder.Add(LibraryFolder.Sp, 10, 7, "CП РК 2.02-101-2022", "ПОЖАРНАЯ БЕЗОПАСНОСТЬ ЗДАНИЙ", "007 whatever name.pdf", LibraryFolder.Pdf("x"));
        this.folder.Seal();
        var meta = SourceMetadata.Load(this.folder.Path).For(Path.Combine(this.folder.Path, LibraryFolder.Sp, "007 whatever name.pdf"));

        Assert.Equal("CП РК 2.02-101-2022", meta.Designation);
        Assert.Equal(Designations.Key("сп рк 2.02-101-2022"), Designations.Key(meta.Designation!));
        Assert.Equal("ПОЖАРНАЯ БЕЗОПАСНОСТЬ ЗДАНИЙ", meta.Title);
        Assert.Equal("Свод правил Республики Казахстан (СП РК)", meta.Section);
        Assert.Equal("https://example.test/7", meta.SourceUrl);
        Assert.False(meta.Skipped);
    }

    [Fact]
    public void Estimate_collections_are_skipped()
    {
        this.folder.Add(LibraryFolder.Estimates, 12, 1, "ССЦ", "Сборник", "001 prices.pdf", LibraryFolder.Pdf("x"));
        this.folder.AddUnlisted(Path.Combine(LibraryFolder.Estimates, "stray.pdf"), LibraryFolder.Pdf("y"));
        this.folder.Seal();
        var metadata = SourceMetadata.Load(this.folder.Path);

        Assert.True(metadata.For(Path.Combine(this.folder.Path, LibraryFolder.Estimates, "001 prices.pdf")).Skipped);
        Assert.True(metadata.For(Path.Combine(this.folder.Path, LibraryFolder.Estimates, "stray.pdf")).Skipped);
    }

    [Fact]
    public void A_stray_file_takes_its_designation_from_the_name_and_a_sidecar_overrides_all_fields()
    {
        var stray = this.Put(Path.Combine("МЧС", "12 СН РК 3.04-11-2013 Заголовок.pdf"), LibraryFolder.Pdf("x"));
        var sidecar = this.Put(Path.Combine("МЧС", "ГОСТ 1.pdf"), LibraryFolder.Pdf("x"));
        this.Put(Path.Combine("МЧС", "ГОСТ 1.pdf.json"), """{"designation":"ГОСТ 1-2000","title":"Т","section":"Материалы"}"""u8.ToArray());
        var metadata = SourceMetadata.Load(this.folder.Path);

        var named = metadata.For(stray);
        Assert.Equal("СН РК 3.04-11-2013", named.Designation);
        Assert.Equal("Заголовок", named.Title);
        Assert.Equal("МЧС", named.Section);

        var meta = metadata.For(sidecar);
        Assert.Equal("ГОСТ 1-2000", meta.Designation);
        Assert.Equal("Т", meta.Title);
        Assert.Equal("Материалы", meta.Section);
    }

    [Fact]
    public void The_older_sidecar_names_still_give_a_title()
    {
        var path = this.Put(Path.Combine("МЧС", "СТ РК 1-2020.pdf"), LibraryFolder.Pdf("x"));
        this.Put(Path.Combine("МЧС", "СТ РК 1-2020.json"), """{"title_ru":"Из сайдкара"}"""u8.ToArray());

        Assert.Equal("Из сайдкара", SourceMetadata.Load(this.folder.Path).For(path).Title);
    }

    [Fact]
    public void Empty_sidecar_fields_fall_back_to_the_file_name()
    {
        var path = this.Put(Path.Combine("МЧС", "СТ РК 1-2020 Название.pdf"), LibraryFolder.Pdf("x"));
        this.Put(Path.Combine("МЧС", "СТ РК 1-2020 Название.pdf.json"), """{"designation":"","title":"  ","section":"Материалы"}"""u8.ToArray());

        var meta = SourceMetadata.Load(this.folder.Path).For(path);
        Assert.Equal("СТ РК 1-2020", meta.Designation);
        Assert.Equal("Название", meta.Title);
        Assert.Equal("Материалы", meta.Section);
    }

    [Fact]
    public void The_title_from_a_name_does_not_repeat_the_designation()
    {
        var only = this.Put(Path.Combine("МЧС", "ГОСТ 26633-2015.pdf"), LibraryFolder.Pdf("x"));
        var dashed = this.Put(Path.Combine("МЧС", "ГОСТ 1-2000 — Бетоны тяжёлые.pdf"), LibraryFolder.Pdf("x"));
        this.folder.Add(LibraryFolder.Sp, 10, 9, "СП РК 9.09-1-2020", "", "009 СП РК 9.09-1-2020 Без названия в каталоге.pdf", LibraryFolder.Pdf("x"));
        this.folder.Seal();
        var metadata = SourceMetadata.Load(this.folder.Path);

        Assert.Equal("ГОСТ 26633-2015", metadata.For(only).Title);
        Assert.Equal("Бетоны тяжёлые", metadata.For(dashed).Title);
        Assert.Equal("Без названия в каталоге", metadata.For(Path.Combine(this.folder.Path, LibraryFolder.Sp, "009 СП РК 9.09-1-2020 Без названия в каталоге.pdf")).Title);
    }

    [Fact]
    public void A_damaged_catalogue_is_ignored_and_names_give_the_metadata()
    {
        var path = this.Put(Path.Combine("МЧС", "ГОСТ 1-2000 Огнестойкость.pdf"), LibraryFolder.Pdf("x"));
        this.Put(Path.Combine("_meta", "manifest.json"), "[{\"g\": "u8.ToArray());
        this.Put(Path.Combine("_meta", "get.json"), "not json"u8.ToArray());

        var meta = SourceMetadata.Load(this.folder.Path).For(path);

        Assert.Equal("ГОСТ 1-2000", meta.Designation);
        Assert.Equal("Огнестойкость", meta.Title);
    }
}

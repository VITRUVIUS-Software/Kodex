using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Kodex.Tests.Testing;

/// <summary>A tiny norms folder laid out like the real corpus: section folders, <c>_meta/manifest.json</c> and <c>_meta/get.json</c>. Files are made here, so the repository holds no binaries.</summary>
public sealed class LibraryFolder : IDisposable
{
    public const string Sp = "11 Свод правил Республики Казахстан (СП РК)";
    public const string Estimates = "13 Сборники сметных цен Республики Казахстан";

    private readonly List<(int Group, int Number, string Code, string Title, string Relative, string Url)> rows = [];

    public LibraryFolder()
    {
        this.Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kodex-library-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.Path);
    }

    public string Path { get; }

    /// <summary>Puts <paramref name="content"/> in the section folder and lists it in the manifest as row <paramref name="number"/> of <paramref name="group"/>.</summary>
    public string Add(string section, int group, int number, string code, string title, string name, byte[] content)
    {
        var relative = System.IO.Path.Combine(section, name);
        this.AddUnlisted(relative, content);
        this.rows.Add((group, number, code, title, relative, $"https://example.test/{number}"));
        return Sha(content);
    }

    public void AddUnlisted(string relative, byte[] content)
    {
        var path = System.IO.Path.Combine(this.Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    /// <summary>Writes <c>_meta</c>: 15 groups, group 10 is the СП РК section, group 12 the estimates.</summary>
    public LibraryFolder Seal()
    {
        var names = Enumerable.Range(0, 15).Select(g => g == 10 ? "Свод правил Республики Казахстан (СП РК)" : g == 12 ? "Сборники сметных цен Республики Казахстан" : $"Section {g}").ToList();
        var manifest = names.Select((name, g) => new
        {
            g = name,
            rows = this.rows.Where(r => r.Group == g).Select(r => new { n = r.Number, code = r.Code, title = r.Title, urls = new[] { r.Url } }),
        });
        var get = this.rows.Select(r => new { g = r.Group, n = r.Number, url = r.Url, file = ".\\" + r.Relative.Replace('/', '\\'), status = 200, sha256 = Sha(File.ReadAllBytes(System.IO.Path.Combine(this.Path, r.Relative))) });
        var meta = System.IO.Path.Combine(this.Path, "_meta");
        Directory.CreateDirectory(meta);
        File.WriteAllText(System.IO.Path.Combine(meta, "manifest.json"), JsonSerializer.Serialize(manifest));
        File.WriteAllText(System.IO.Path.Combine(meta, "get.json"), JsonSerializer.Serialize(get));
        return this;
    }

    public void Dispose()
    {
        Directory.Delete(this.Path, true);
    }

    public static string Sha(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>A PDF with one page per text; an empty text makes a page with no text layer (a scan).</summary>
    public static byte[] Pdf(params string[] pages)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var text in pages)
        {
            var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            if (text != "")
            {
                page.AddText(text, 12, new PdfPoint(25, 700), font);
            }
        }
        return builder.Build();
    }

    public static byte[] Docx(IEnumerable<string> paragraphs)
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(paragraphs.Select(text => new Paragraph(new Run(new Text(text))))));
        }
        return stream.ToArray();
    }

    public static byte[] Html(IEnumerable<string> paragraphs) =>
        Encoding.UTF8.GetBytes("<!doctype html><meta charset=\"utf-8\"><title>t</title><body>" + string.Concat(paragraphs.Select(p => $"<p>{p}</p>")) + "</body>");

    public static byte[] Zip(params (string Name, byte[] Content)[] entries) => Zip(null, entries);

    /// <summary>With an encoding, names are written in it and without the UTF-8 flag, as Windows packs a folder.</summary>
    public static byte[] Zip(System.Text.Encoding? names, params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true, names))
        {
            foreach (var (name, content) in entries)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(content);
            }
        }
        return stream.ToArray();
    }
}

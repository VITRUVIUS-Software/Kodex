using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using AngleSharp.Html.Parser;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Kodex.Library;

/// <summary>The text of a file by pages; or why there is none: a <see cref="Scan"/> has only pictures, <see cref="Unsupported"/> cannot be read.</summary>
public sealed record Extraction(string Status, IReadOnlyList<string> Pages, string? Reason = null)
{
    public const string Indexed = "indexed";
    public const string Scan = "scan";
    public const string Unsupported = "unsupported";

    public static Extraction Refused(string status, string reason) => new(status, [], reason);
}

public static class TextExtraction
{
    public const string Pdf = "pdf";
    public const string Docx = "docx";
    public const string Doc = "doc";
    public const string Html = "html";
    public const string Zip = "zip";
    public const string Rar = "rar";
    public const string Unknown = "unknown";

    private const int PartLength = 3000;
    internal const int MinCharactersPerPage = 20;

    /// <summary>The format by the first bytes; the extension decides only for text files, which have no signature.</summary>
    public static string Detect(string path)
    {
        Span<byte> head = stackalloc byte[8];
        int read;
        using (var stream = File.OpenRead(path))
        {
            read = stream.Read(head);
        }
        head = head[..read];
        if (head.StartsWith("%PDF"u8))
        {
            return Pdf;
        }
        if (head.StartsWith("Rar!"u8))
        {
            return Rar;
        }
        if (head.StartsWith(new byte[] { 0xD0, 0xCF, 0x11, 0xE0 }))
        {
            // Old Word and old Excel look the same.
            return Path.GetExtension(path).Equals(".xls", StringComparison.OrdinalIgnoreCase) ? Unknown : Doc;
        }
        if (head.StartsWith("PK\x03\x04"u8))
        {
            try
            {
                using var archive = ZipFile.OpenRead(path);
                return archive.GetEntry("word/document.xml") is null ? Zip : Docx;
            }
            catch (InvalidDataException)
            {
                // Damaged: the import says why when it tries to open it.
                return Zip;
            }
        }
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension is ".html" or ".htm" || head.StartsWith("<"u8) ? Html : Unknown;
    }

    public static Extraction Pages(string path)
    {
        var format = Detect(path);
        try
        {
            return format switch
            {
                Pdf => FromPdf(path),
                Docx => Text(DocxParagraphs(path)),
                Html => Text(HtmlParagraphs(path)),
                Doc => FromDoc(path),
                Rar => Extraction.Refused(Extraction.Unsupported, "RAR archives are not unpacked"),
                _ => Extraction.Refused(Extraction.Unsupported, $"unknown format ({format})"),
            };
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Extraction.Refused(Extraction.Unsupported, $"{e.GetType().Name}: {e.Message}");
        }
    }

    private static Extraction FromPdf(string path)
    {
        using var pdf = PdfDocument.Open(path);
        var pages = new List<string>(pdf.NumberOfPages);
        foreach (var page in pdf.GetPages())
        {
            // Words in reading order with spaces and line breaks; page.Text glues words that sit close together.
            pages.Add(Clean(ContentOrderTextExtractor.GetText(page)));
        }
        // ponytail: a page with only a stray number still counts as text; real scans have none.
        return pages.Count == 0 || pages.Sum(p => p.Length) / pages.Count < MinCharactersPerPage
            ? Extraction.Refused(Extraction.Scan, "no text layer")
            : new Extraction(Extraction.Indexed, pages);
    }

    private static Extraction FromDoc(string path)
    {
        var soffice = OnPath("soffice");
        if (soffice is null)
        {
            return Extraction.Refused(Extraction.Unsupported, "soffice is not on PATH");
        }
        var output = Directory.CreateTempSubdirectory("kodex-doc-");
        try
        {
            var start = new ProcessStartInfo(soffice) { UseShellExecute = false, CreateNoWindow = true };
            // Conversions run in parallel; one shared LibreOffice profile would make them fail each other.
            var profile = "-env:UserInstallation=file:///" + output.FullName.Replace('\\', '/') + "/profile";
            foreach (var argument in new[] { "--headless", profile, "--convert-to", "docx", "--outdir", output.FullName, path })
            {
                start.ArgumentList.Add(argument);
            }
            using var process = Process.Start(start)!;
            if (!process.WaitForExit(TimeSpan.FromMinutes(2)))
            {
                process.Kill(true);
                return Extraction.Refused(Extraction.Unsupported, "soffice timed out");
            }
            var converted = Path.Combine(output.FullName, Path.GetFileNameWithoutExtension(path) + ".docx");
            return File.Exists(converted)
                ? Text(DocxParagraphs(converted))
                : Extraction.Refused(Extraction.Unsupported, "soffice could not convert the file");
        }
        finally
        {
            output.Delete(true);
        }
    }

    internal static string? OnPath(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(directory => new[] { Path.Combine(directory, program), Path.Combine(directory, program + ".exe") })
            .FirstOrDefault(File.Exists);

    private static IEnumerable<string> DocxParagraphs(string path)
    {
        using var document = WordprocessingDocument.Open(path, false);
        return document.MainDocumentPart?.Document?.Body?.Descendants<Paragraph>().Select(p => p.InnerText).ToList() ?? [];
    }

    private static IEnumerable<string> HtmlParagraphs(string path)
    {
        using var stream = File.OpenRead(path);
        var document = new HtmlParser().ParseDocument(stream);
        foreach (var junk in document.QuerySelectorAll("script, style, svg, sup").ToList())
        {
            junk.Remove();
        }
        const string blocks = "p, li, h1, h2, h3, h4, h5, h6, pre, td, th";
        // Only the innermost blocks, so a paragraph inside a list item is not counted twice.
        return document.QuerySelectorAll(blocks).Where(e => e.QuerySelector(blocks) is null).Select(e => e.TextContent).ToList();
    }

    /// <summary>Paragraphs into parts of about <see cref="PartLength"/> characters, cut between paragraphs.</summary>
    private static Extraction Text(IEnumerable<string> paragraphs)
    {
        var parts = new List<string>();
        var part = new StringBuilder();
        foreach (var paragraph in paragraphs.Select(p => Clean(p)).Where(p => p.Length > 0))
        {
            if (part.Length > 0 && part.Length + paragraph.Length > PartLength)
            {
                parts.Add(part.ToString());
                part.Clear();
            }
            part.Append(part.Length > 0 ? "\n" : "").Append(paragraph);
        }
        if (part.Length > 0)
        {
            parts.Add(part.ToString());
        }
        return parts.Count == 0 ? Extraction.Refused(Extraction.Unsupported, "no text") : new Extraction(Extraction.Indexed, parts);
    }

    // PostgreSQL text cannot hold NUL.
    internal static string Clean(string text) => text.Replace("\0", "").Replace(' ', ' ').Trim();
}

using System.Diagnostics;
using UglyToad.PdfPig;

namespace Kodex.Library;

/// <summary>
/// The text of a scanned PDF, recognized page by page with pdftoppm (poppler-utils) and Tesseract (Russian and Kazakh),
/// both run as programs, as LibreOffice is for .doc. The image has them; a machine without them leaves scans as scans.
/// </summary>
public static class Ocr
{
    // The two outcomes that say something about the file itself: it is not tried again until it changes.
    // Any other reason (a program failed, the file could not be read) may pass, and the next scan tries again.
    public const string NoText = "ocr: no text";
    public const string TimedOut = "ocr: timed out";

    private static readonly TimeSpan PageTimeout = TimeSpan.FromMinutes(2);

    /// <summary>pdftoppm and tesseract are on PATH, and Tesseract has the Russian and Kazakh languages and orientation detection (osd).</summary>
    public static bool Available()
    {
        if (TextExtraction.OnPath("pdftoppm") is null || TextExtraction.OnPath("tesseract") is not { } tesseract)
        {
            return false;
        }
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var (_, output, error) = RunAsync(tesseract, ["--list-langs"], timeout.Token).GetAwaiter().GetResult();
            // Older versions print the list to stderr.
            var languages = (output + "\n" + error).Split('\n', StringSplitOptions.TrimEntries);
            return languages.Contains("rus") && languages.Contains("kaz") && languages.Contains("osd");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>
    /// Every page as a picture (300 dpi, grey) into Tesseract; <paramref name="page"/> hears of each page before it is read.
    /// <see cref="Extraction.Indexed"/> on the same terms as a PDF with a text layer, otherwise <see cref="Extraction.Scan"/> with an "ocr: …" reason.
    /// </summary>
    public static async Task<Extraction> PagesAsync(string pdf, Action<int, int>? page, CancellationToken cancellationToken)
    {
        int total;
        using (var document = PdfDocument.Open(pdf))
        {
            total = document.NumberOfPages;
        }
        var pdftoppm = TextExtraction.OnPath("pdftoppm") ?? throw new InvalidOperationException("pdftoppm is not on PATH");
        var tesseract = TextExtraction.OnPath("tesseract") ?? throw new InvalidOperationException("tesseract is not on PATH");
        var folder = Directory.CreateTempSubdirectory("kodex-ocr-");
        try
        {
            var picture = Path.Combine(folder.FullName, "page");
            var pages = new List<string>(total);
            for (var n = 1; n <= total; n++)
            {
                page?.Invoke(n, total);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(PageTimeout);
                try
                {
                    // -singlefile: the picture is page.png, not page-01.png with as many digits as the page count has.
                    var number = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var (code, _, error) = await RunAsync(pdftoppm, ["-r", "300", "-gray", "-f", number, "-l", number, "-png", "-singlefile", pdf, picture], timeout.Token);
                    if (code != 0)
                    {
                        return Refused(error, "pdftoppm");
                    }
                    // --psm 1: layout with orientation detection (the "osd" data comes with tesseract-ocr), so a page scanned sideways
                    // or upside down is turned before it is read. Tesseract turns it only when sure; otherwise it reads the page as it is.
                    (code, var text, error) = await RunAsync(tesseract, [picture + ".png", "stdout", "-l", "rus+kaz", "--psm", "1"], timeout.Token);
                    if (code != 0)
                    {
                        return Refused(error, "tesseract");
                    }
                    pages.Add(TextExtraction.Clean(text));
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return Extraction.Refused(Extraction.Scan, TimedOut);
                }
            }
            return pages.Count == 0 || pages.Sum(p => p.Length) / pages.Count < TextExtraction.MinCharactersPerPage
                ? Extraction.Refused(Extraction.Scan, NoText)
                : new Extraction(Extraction.Indexed, pages);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    // What the program said last is usually why it stopped.
    private static Extraction Refused(string error, string program) =>
        Extraction.Refused(Extraction.Scan, "ocr: " + (error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? $"{program} failed"));

    // Killed with its children when cancelled. One thread: the server is the organization's, recognition must not take all of it.
    private static async Task<(int Code, string Output, string Error)> RunAsync(string program, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        start.Environment["OMP_THREAD_LIMIT"] = "1";
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            throw;
        }
    }
}

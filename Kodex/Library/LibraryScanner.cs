using System.IO.Compression;
using System.Security.Cryptography;
using Kodex.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pgvector;

namespace Kodex.Library;

/// <summary>
/// Keeps the index in step with the library folder: a document per file (or ZIP entry), identified by its path,
/// read again only when the file changed. The folder is only read, never written.
/// </summary>
public sealed class LibraryScanner
{
    public const string Unavailable = "library-unavailable";

    private const int PagesPerStatement = 100;
    // The model's memory grows with the batch: 16 passages of 512 tokens took 1.1 GB at the peak, 4 take 0.5 GB, and are no slower.
    private const int PassagesPerBatch = 4;
    // The third phase gives way after this long, between documents: the next scan reads new files and goes on (the timer's default is 10 minutes).
    internal static readonly TimeSpan EmbeddingBudget = TimeSpan.FromMinutes(30);
    private const int MaxArchiveEntries = 1000;
    internal const long MaxArchiveBytes = 200_000_000;

    // The designation weighs most, then the title, then the text: a hit in the name ranks above a hit in the body.
    private const string Named = "setweight(to_tsvector('russian', coalesce(@designation::text, '')), 'A') || setweight(to_tsvector('russian', @title), 'B')";
    private const string InsertPages = $"""
        insert into kodex.pages (document_id, number, text, search)
        select @document, page.number, page.text, {Named} || setweight(to_tsvector('russian', page.text), 'D')
        from unnest(@numbers, @texts) as page(number, text)
        """;
    private const string RefreshSearch = $"update kodex.pages set search = {Named} || setweight(to_tsvector('russian', text), 'D') where document_id = @document";

    private readonly KodexDbContext database;
    private readonly ScanState state;
    private readonly TimeProvider time;
    private readonly string library;
    private readonly ILogger<LibraryScanner> logger;

    // One scan per instance (the scanner is scoped): the rows by identity, those the folder still has, and the counts.
    private readonly Dictionary<(string Path, string? Entry), Document> rows = [];
    private readonly HashSet<Document> seen = [];
    // Rows counted as seen without being read (an archive that cannot be opened now, a folder not listed to the end): not recognized.
    private readonly HashSet<Document> kept = [];
    private int indexed;
    private int unchanged;
    private int scans;
    private int unsupported;

    public LibraryScanner(KodexDbContext database, ScanState state, TimeProvider time, IConfiguration configuration, Embeddings embeddings, ILogger<LibraryScanner> logger)
    {
        this.Embed = embeddings.Passages;
        this.CanEmbed = () => embeddings.Available;
        this.logger = logger;
        this.database = database;
        this.state = state;
        this.time = time;
        this.library = configuration.GetValue("Kodex:Library", "/library")!;
    }

    public async Task<ScanSummary> RunAsync(CancellationToken cancellationToken)
    {
        if (!this.Reachable())
        {
            return new ScanSummary(0, 0, 0, 0, 0, Unavailable);
        }
        var (files, folders) = this.Files();
        // Untracked: a save then touches one row, not the whole library (a tracked set makes the first scan quadratic).
        var documents = await this.database.Set<Document>().AsNoTracking().ToListAsync(cancellationToken);
        // A mount that is not up yet looks just like a library whose files were all deleted; the first is far likelier,
        // and taking it for the second would mark every document missing and drop its text.
        if (files.Count == 0 && documents.Any(d => d.Status != Document.Missing))
        {
            return new ScanSummary(0, 0, 0, 0, 0, Unavailable);
        }
        foreach (var document in documents)
        {
            this.rows[(document.Path, document.Entry)] = document;
        }
        var byPath = documents.ToLookup(d => d.Path);

        this.state.Total = files.Count;
        this.state.Done = 0;
        // ponytail: one file at a time; a rescan reads only changed files. Parallel reading (as the Kaska.Cloud import) if the first scan is too slow.
        foreach (var (path, relative, meta) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            this.state.Current = relative;
            this.Reading?.Invoke(relative);
            var existing = byPath[relative].ToList();
            try
            {
                await this.ScanFileAsync(path, relative, meta, existing, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // The share dropped mid-scan: every file left would fail the same way and lose its text, and the
                // missing pass would drop the rest. Stop here; what was not reached stays as it was.
                if (!this.Reachable())
                {
                    return new ScanSummary(this.indexed, this.unchanged, this.scans, this.unsupported, 0, Unavailable);
                }
                if (e is IOException or UnauthorizedAccessException && existing.Any(d => d.Entry is not null))
                {
                    // An archive that cannot be opened now keeps its entries as they were (and adds no row for itself);
                    // their old stamps make the next scan try it again.
                    this.seen.UnionWith(existing);
                    this.kept.UnionWith(existing);
                }
                else
                {
                    // One file that cannot be read (a copy in progress, no permission) never stops the scan.
                    await this.RefuseAsync(relative, null, meta, e, cancellationToken);
                }
            }
            this.state.Done++;
        }
        this.state.Current = null;
        // What a folder could not list is not known to be gone. A folder below it that was listed to the end still
        // tells what is gone from it: a row goes by the deepest folder of its path the scan reached.
        var unlisted = this.rows.Values.Where(d => !folders[Reached(d.Path, folders)] && !this.seen.Contains(d)).ToList();
        this.seen.UnionWith(unlisted);
        this.kept.UnionWith(unlisted);

        var missing = 0;
        foreach (var document in this.rows.Values.Where(d => !this.seen.Contains(d) && d.Status != Document.Missing))
        {
            // The row stays, so marks keep their document; the text goes, so search does not find what is gone.
            document.Status = Document.Missing;
            document.Reason = null;
            document.PageCount = 0;
            await this.WriteAsync(document, [], cancellationToken);
            missing++;
        }
        var (recognized, unrecognized, reachable) = await this.RecognizeAllAsync(cancellationToken);
        // The share dropped: the scan ends as soon as it can, as it does in the first two phases.
        var embedded = reachable ? await this.EmbedAllAsync(cancellationToken) : 0;
        return new ScanSummary(this.indexed, this.unchanged, this.scans, this.unsupported, missing, reachable ? null : Unavailable)
        {
            Recognized = recognized,
            Unrecognized = unrecognized,
            Embedded = embedded,
            // A clean scan with unseen files must not look clean to the administrator.
            Unlisted = folders.Where(f => !f.Value).Select(f => f.Key).Order(StringComparer.Ordinal).Take(ScanSummary.MaxUnlisted).ToList(),
        };
    }

    // The second phase: the scans of this library nobody tried yet, one by one, after every text document is in the index.
    // Only "no text" and "timed out" are kept (Ocr = failed) until the file changes; any other failure leaves the scan untried
    // with its reason, for the next scan to try again. A stop leaves the document as it was.
    // False when the library went away midway: the scans left stay as they were.
    private async Task<(int Recognized, int Unrecognized, bool Reachable)> RecognizeAllAsync(CancellationToken cancellationToken)
    {
        var scans = this.seen.Where(d => d.Status == Document.Scan && d.Ocr is null && !this.kept.Contains(d))
            .OrderBy(d => d.Path, StringComparer.Ordinal).ThenBy(d => d.Entry, StringComparer.Ordinal).ToList();
        if (scans.Count == 0)
        {
            return (0, 0, true);
        }
        if (!this.CanRecognize())
        {
            this.logger.LogWarning("{Count} scans are not recognized: pdftoppm and tesseract with the rus, kaz and osd data are not on PATH", scans.Count);
            return (0, 0, true);
        }
        var (recognized, unrecognized) = (0, 0);
        this.state.Recognizing = true;
        try
        {
            foreach (var document in scans)
            {
                cancellationToken.ThrowIfCancellationRequested();
                this.state.Current = document.Entry is null ? document.Path : $"{document.Path}/{document.Entry}";
                (this.state.Page, this.state.Pages) = (0, 0);
                Extraction extraction;
                try
                {
                    extraction = await this.RecognizeAsync(document, cancellationToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // As in the first phase: the share dropped, and every scan left would fail the same way. They stay as they were.
                    if (!this.Reachable())
                    {
                        return (recognized, unrecognized, false);
                    }
                    extraction = Extraction.Refused(Extraction.Scan, $"ocr: {e.GetType().Name}: {e.Message}");
                }
                document.Status = extraction.Status;
                document.Reason = extraction.Reason;
                document.PageCount = extraction.Pages.Count;
                document.Ocr = extraction.Status == Document.Indexed ? Document.OcrDone
                    : extraction.Reason is Ocr.NoText or Ocr.TimedOut ? Document.OcrFailed
                    : null;
                try
                {
                    await this.WriteAsync(document, extraction.Pages, cancellationToken);
                }
                catch (Exception e) when (RowRefused(e))
                {
                    // Unlikely (a search vector is per page); not a verdict on the file, so the next scan tries again.
                    this.database.ChangeTracker.Clear();
                    var refusal = (e as PostgresException ?? e.InnerException as PostgresException)!;
                    (document.Status, document.PageCount, document.Ocr) = (Document.Scan, 0, null);
                    document.Reason = refusal.SqlState == PostgresErrorCodes.ProgramLimitExceeded ? "ocr: the text is too large for the search index" : "ocr: the database refused the text";
                    await this.WriteAsync(document, [], cancellationToken);
                }
                if (document.Ocr == Document.OcrDone)
                {
                    recognized++;
                }
                else if (document.Ocr == Document.OcrFailed)
                {
                    unrecognized++;
                }
            }
        }
        finally
        {
            (this.state.Recognizing, this.state.Current, this.state.Page, this.state.Pages) = (false, null, 0, 0);
        }
        return (recognized, unrecognized, true);
    }

    // The third phase: the indexed documents without passages of this model (new, read anew, or embedded by another model), one by one.
    // It reads the index, not the library. A stop leaves the document as it was; a failure leaves it without passages, for the next scan to try again.
    private async Task<int> EmbedAllAsync(CancellationToken cancellationToken)
    {
        var documents = await this.database.Set<Document>().AsNoTracking()
            .Where(d => d.Status == Document.Indexed && d.EmbeddingModel != Embeddings.Model)
            .Select(d => new { d.Id, d.Path, d.Entry }).ToListAsync(cancellationToken);
        if (documents.Count == 0)
        {
            return 0;
        }
        if (!this.CanEmbed())
        {
            this.logger.LogWarning("{Count} documents are not embedded, search finds them by words only: the model files are not in Kodex:Embeddings:Path", documents.Count);
            return 0;
        }
        documents = documents.OrderBy(d => d.Path, StringComparer.Ordinal).ThenBy(d => d.Entry, StringComparer.Ordinal).ToList();
        var embedded = 0;
        var started = this.time.GetUtcNow();
        this.state.Embedding = true;
        try
        {
            for (var n = 0; n < documents.Count; n++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (this.time.GetUtcNow() - started >= EmbeddingBudget)
                {
                    this.logger.LogInformation("{Count} documents are left to embed; the next scan goes on", documents.Count - n);
                    break;
                }
                var document = documents[n];
                this.state.Current = document.Entry is null ? document.Path : $"{document.Path}/{document.Entry}";
                (this.state.Page, this.state.Pages) = (n + 1, documents.Count);
                try
                {
                    await this.EmbedAsync(document.Id, cancellationToken);
                    embedded++;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    this.logger.LogWarning(e, "\"{Document}\" was not embedded; the next scan tries again", this.state.Current);
                    this.database.ChangeTracker.Clear();
                }
            }
        }
        finally
        {
            (this.state.Embedding, this.state.Current, this.state.Page, this.state.Pages) = (false, null, 0, 0);
        }
        return embedded;
    }

    // The vectors first, then one transaction: the old passages go and the new come, or neither. Of the row only the model
    // is written: an administrator may have set the validity since the scan began.
    private async Task EmbedAsync(Id document, CancellationToken cancellationToken)
    {
        var pages = await this.database.Set<Page>().AsNoTracking().Where(p => p.DocumentId == document).OrderBy(p => p.Number)
            .Select(p => new { p.Number, p.Text }).ToListAsync(cancellationToken);
        var passages = pages.SelectMany(p => Passages.Split(p.Text).Select((text, i) => new Passage { DocumentId = document, Page = p.Number, Number = i + 1, Text = text })).ToList();
        // On a thread of its own: the model holds it for seconds a batch, and requests need the pool's threads.
        await Task.Factory.StartNew(() =>
        {
            for (var from = 0; from < passages.Count; from += PassagesPerBatch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batch = passages.Skip(from).Take(PassagesPerBatch).ToList();
                var vectors = this.Embed(batch.Select(p => p.Text).ToList());
                for (var i = 0; i < batch.Count; i++)
                {
                    batch[i].Embedding = new Vector(vectors[i]);
                }
            }
        }, cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await using var transaction = await this.database.Database.BeginTransactionAsync(cancellationToken);
        await this.database.Database.ExecuteSqlRawAsync(
            "delete from kodex.passages where document_id = @document",
            [new NpgsqlParameter("document", document.Value)],
            cancellationToken);
        this.database.AddRange(passages);
        await this.database.SaveChangesAsync(cancellationToken);
        await this.database.Set<Document>().Where(d => d.Id == document).ExecuteUpdateAsync(s => s.SetProperty(d => d.EmbeddingModel, Embeddings.Model), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        this.database.ChangeTracker.Clear();
    }

    // A plain file is read where it is; an entry from a temporary copy, as the first phase reads it.
    private async Task<Extraction> RecognizeAsync(Document document, CancellationToken cancellationToken)
    {
        void Page(int page, int pages) => (this.state.Page, this.state.Pages) = (page, pages);
        var path = Path.Combine(this.library, document.Path);
        if (document.Entry is null)
        {
            return await this.Recognize(path, Page, cancellationToken);
        }
        var extracted = Path.Combine(Path.GetTempPath(), $"kodex-{Id.New()}.pdf");
        try
        {
            using (var archive = Archives.Open(path))
            {
                var entry = archive.GetEntry(document.Entry) ?? throw new InvalidDataException("the entry is no longer in the archive");
                await using var output = File.Create(extracted);
                await using var input = await entry.OpenAsync(cancellationToken);
                await input.CopyToAsync(new LimitedStream(output, entry.Length), cancellationToken);
            }
            return await this.Recognize(extracted, Page, cancellationToken);
        }
        finally
        {
            File.Delete(extracted);
        }
    }

    // The deepest folder of a library path ("a/b/c.pdf") that the scan reached; the root "." is always reached.
    private static string Reached(string path, Dictionary<string, bool> folders)
    {
        var folder = path;
        do
        {
            var cut = folder.LastIndexOf('/');
            folder = cut < 0 ? "." : folder[..cut];
        }
        while (!folders.ContainsKey(folder));
        return folder;
    }

    /// <summary>Called with each file before it is read; lets a test drop the share at a given file.</summary>
    internal Action<string>? Reading { get; set; }

    /// <summary>Recognizes a scanned PDF; lets a test stand in for Tesseract.</summary>
    internal Func<string, Action<int, int>?, CancellationToken, Task<Extraction>> Recognize { get; set; } = Ocr.PagesAsync;

    /// <summary>Whether scans can be recognized here; lets a test say yes or no whatever is installed.</summary>
    internal Func<bool> CanRecognize { get; set; } = Ocr.Available;

    /// <summary>Vectors of passages; lets a test stand in for the model.</summary>
    internal Func<IReadOnlyList<string>, float[][]> Embed { get; set; }

    /// <summary>Whether the model is here; lets a test say yes or no whatever is installed.</summary>
    internal Func<bool> CanEmbed { get; set; }

    /// <summary>Lists one folder; lets a test break a listing off midway, as Linux does at a name over 255 bytes.</summary>
    internal Func<DirectoryInfo, IEnumerable<FileSystemInfo>> Listing { get; set; } = folder => folder.EnumerateFileSystemInfos("*", ListingOptions);

    // Inaccessible folders are not ignored: one the service may not list keeps its documents rather than having them taken for deleted.
    private static readonly EnumerationOptions ListingOptions = new() { IgnoreInaccessible = false };

    // The root is there and this user may list it. Not ignoring inaccessible entries, so a folder the service
    // cannot read is "unavailable", not an empty library (which on a first install would look like success).
    private bool Reachable()
    {
        try
        {
            _ = Directory.EnumerateFileSystemEntries(this.library).Any();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Documents only: catalogue (_meta) and sidecar JSONs describe them, and the catalogue may say a file is skipped (price collections).
    // Also every folder reached ("." is the root, else "a/b"), true when listed to the end. What was listed before a break is still scanned.
    private (List<(string Path, string Relative, FileMetadata Meta)> Files, Dictionary<string, bool> Folders) Files()
    {
        var metadata = SourceMetadata.Load(this.library, this.logger);
        var paths = new List<string>();
        var reached = new Dictionary<string, bool>(StringComparer.Ordinal);
        // Folder by folder, so one bad folder costs only its own rest.
        var pending = new Stack<string>([this.library]);
        while (pending.TryPop(out var folder))
        {
            var relative = Path.GetRelativePath(this.library, folder).Replace('\\', '/');
            reached[relative] = true;
            try
            {
                foreach (var entry in this.Listing(new DirectoryInfo(folder)))
                {
                    if (entry is DirectoryInfo)
                    {
                        // A link to a folder (symlink, junction) is not followed: one that loops in a share would grow the paths until the OS refuses them.
                        if (entry.LinkTarget is null)
                        {
                            pending.Push(entry.FullName);
                        }
                    }
                    else
                    {
                        paths.Add(entry.FullName);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Linux takes a name of at most 255 bytes (about 127 Cyrillic letters), NTFS up to 255 letters: a longer name
                // on a share ends the listing of its folder with "Input/output error", and the files after it go unseen too.
                this.logger.LogWarning(e, "Library folder \"{Folder}\" was not listed to the end; a file name there may be longer than 255 bytes", folder);
                reached[relative] = false;
            }
        }
        var files = paths
            .Select(path => (Path: path, Relative: Path.GetRelativePath(this.library, path).Replace('\\', '/')))
            .Where(file => !file.Relative.Split('/').Contains("_meta") && !file.Relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .Select(file => (file.Path, file.Relative, Meta: metadata.For(file.Path)))
            .Where(file => !file.Meta.Skipped)
            .OrderBy(file => file.Relative, StringComparer.Ordinal)
            .ToList();
        return (files, reached);
    }

    private async Task ScanFileAsync(string path, string relative, FileMetadata meta, List<Document> existing, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        var size = info.Length;
        var modified = Stamp(info.LastWriteTimeUtc);
        // Rows left under a garbled name are replaced for good: counted here, they would have the archive read again on every pass.
        existing = existing.Where(d => d.Status != Document.Missing || !Archives.Garbled(d.Entry)).ToList();
        if (existing.Count > 0 && existing.All(d => d.Status != Document.Missing && d.Size == size && d.Modified == modified && !Archives.Garbled(d.Entry)))
        {
            // The file is the same, but its sidecar or the catalogue may have been corrected since.
            foreach (var row in existing)
            {
                var described = row.Entry is not null && existing.Count > 1 ? SourceMetadata.ForEntry(meta, row.Entry) : meta;
                if (!Describes(row, described))
                {
                    Describe(row, described);
                    await this.WriteAsync(row, null, cancellationToken);
                }
            }
            this.seen.UnionWith(existing);
            this.unchanged += existing.Count;
            return;
        }
        var format = TextExtraction.Detect(path);
        if (format == TextExtraction.Zip)
        {
            // A readable archive is only a container: each file inside is a document. An unreadable one is a document itself.
            var reason = await this.ScanArchiveAsync(path, relative, meta, size, modified, cancellationToken);
            if (reason is not null)
            {
                await this.SaveAsync(relative, null, meta, await HashAsync(path, cancellationToken), format, size, modified, Extraction.Refused(Extraction.Unsupported, reason), cancellationToken);
            }
            return;
        }
        await this.ScanContentAsync(path, relative, null, meta, format, size, modified, cancellationToken);
    }

    // Size and time said "changed"; the hash says whether the content did (a copy over the same file does not change it).
    private async Task ScanContentAsync(string file, string relative, string? entry, FileMetadata meta, string format, long size, DateTimeOffset modified, CancellationToken cancellationToken)
    {
        var sha = await HashAsync(file, cancellationToken);
        if (this.rows.GetValueOrDefault((relative, entry)) is { } row && row.Status != Document.Missing && row.Sha256 == sha)
        {
            row.Size = size;
            row.Modified = modified;
            Describe(row, meta);
            await this.WriteAsync(row, null, cancellationToken);
            this.seen.Add(row);
            this.unchanged++;
            return;
        }
        var extraction = format == TextExtraction.Zip
            ? Extraction.Refused(Extraction.Unsupported, (entry ?? relative).EndsWith(".docx", StringComparison.OrdinalIgnoreCase) ? "the file is damaged" : "archives inside archives are not unpacked")
            : TextExtraction.Pages(file);
        await this.SaveAsync(relative, entry, meta, sha, format, size, modified, extraction, cancellationToken);
    }

    // Every file inside an archive is a document of its own, described by the archive (and its own name when there are several). Returns why the archive cannot be unpacked, or null.
    private async Task<string?> ScanArchiveAsync(string path, string relative, FileMetadata meta, long size, DateTimeOffset modified, CancellationToken cancellationToken)
    {
        ZipArchive archive;
        try
        {
            archive = Archives.Open(path);
        }
        catch (InvalidDataException e)
        {
            return e.Message;
        }
        using (archive)
        {
            var entries = archive.Entries.Where(e => e.Name != "").ToList();
            if (entries.Count > MaxArchiveEntries || entries.Sum(e => e.Length) > MaxArchiveBytes)
            {
                return $"the archive has more than {MaxArchiveEntries} files or {MaxArchiveBytes / 1_000_000} MB of content";
            }
            foreach (var entry in entries)
            {
                var described = entries.Count > 1 ? SourceMetadata.ForEntry(meta, entry.FullName) : meta;
                // The library is read-only: an entry is read from a temporary copy. The extension helps tell HTML and XLS apart.
                var extracted = Path.Combine(Path.GetTempPath(), $"kodex-{Id.New()}{Path.GetExtension(entry.Name)}");
                try
                {
                    await using (var output = File.Create(extracted))
                    await using (var input = await entry.OpenAsync(cancellationToken))
                    {
                        // The declared size can lie: stop at what it promised.
                        await input.CopyToAsync(new LimitedStream(output, entry.Length), cancellationToken);
                    }
                    await this.ScanContentAsync(extracted, relative, entry.FullName, described, TextExtraction.Detect(extracted), size, modified, cancellationToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // The archive's stamps, not -1: an entry that fails is tried again when the archive changes, not every scan
                    // (unpacking up to 200 MB every few minutes for one bad entry).
                    await this.SaveAsync(relative, entry.FullName, described, "", TextExtraction.Unknown, size, modified, Failed(e), cancellationToken);
                }
                finally
                {
                    File.Delete(extracted);
                }
            }
        }
        return null;
    }

    private Task RefuseAsync(string relative, string? entry, FileMetadata meta, Exception e, CancellationToken cancellationToken) =>
        // Size -1 never matches the file, so the next scan tries again (the copy may be done by then).
        this.SaveAsync(relative, entry, meta, "", TextExtraction.Unknown, -1, default, Failed(e), cancellationToken);

    private static Extraction Failed(Exception e) => Extraction.Refused(Extraction.Unsupported, $"{e.GetType().Name}: {e.Message}");

    private static bool Describes(Document document, FileMetadata meta) =>
        document.Designation == meta.Designation && document.Title == meta.Title && document.Section == meta.Section && document.SourceUrl == meta.SourceUrl;

    private static void Describe(Document document, FileMetadata meta)
    {
        document.Designation = meta.Designation;
        document.DesignationKey = meta.Designation is null ? null : Designations.Key(meta.Designation);
        document.Title = meta.Title;
        document.Section = meta.Section;
        document.SourceUrl = meta.SourceUrl;
    }

    // The row of this path and entry keeps its Id, so marks made on it stay; a new path is a new row.
    private async Task SaveAsync(string relative, string? entry, FileMetadata meta, string sha, string format, long size, DateTimeOffset modified, Extraction extraction, CancellationToken cancellationToken)
    {
        if (this.rows.GetValueOrDefault((relative, entry)) is not { } document)
        {
            document = new Document { Id = Id.New(), Path = relative, Entry = entry };
            this.database.Add(document);
            this.rows[(relative, entry)] = document;
        }
        this.seen.Add(document);
        Describe(document, meta);
        document.Format = format;
        document.Sha256 = sha;
        document.Size = size;
        document.Modified = modified;
        document.IndexedAt = this.time.GetUtcNow();
        Apply(document, extraction);
        try
        {
            await this.WriteAsync(document, extraction.Pages, cancellationToken);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ProgramLimitExceeded)
        {
            // The text is too much for one search vector: keep the file, drop the text.
            extraction = Extraction.Refused(Extraction.Unsupported, "the text is too large for the search index");
            Apply(document, extraction);
            try
            {
                await this.WriteAsync(document, [], cancellationToken);
            }
            catch (Exception again) when (RowRefused(again))
            {
                this.Skip(document, again);
            }
        }
        catch (Exception e) when (RowRefused(e))
        {
            this.Skip(document, e);
        }
        switch (document.Status)
        {
            case Document.Indexed:
                this.indexed++;
                break;
            case Document.Scan:
                this.scans++;
                break;
            default:
                this.unsupported++;
                break;
        }
    }

    // The database took the request but not the values: a NUL in a name inside an archive, a path too long for the index.
    // A lost connection is not this: it still ends the scan.
    private static bool RowRefused(Exception e) =>
        (e as PostgresException ?? e.InnerException as PostgresException) is { } refusal
        && (refusal.SqlState == PostgresErrorCodes.ProgramLimitExceeded || refusal.SqlState.StartsWith("22", StringComparison.Ordinal));

    // One row the database refuses never stops the scan; a row it already has stays there as it was.
    private void Skip(Document document, Exception e)
    {
        this.logger.LogWarning(e, "The database refused \"{Path}\" (entry \"{Entry}\"); it is skipped", document.Path, document.Entry);
        document.Status = Extraction.Unsupported;
        if (this.database.Entry(document).State == EntityState.Added)
        {
            this.rows.Remove((document.Path, document.Entry));
        }
        // Left pending, it would fail every save after it.
        this.database.ChangeTracker.Clear();
    }

    private static void Apply(Document document, Extraction extraction)
    {
        document.Status = extraction.Status;
        document.Reason = extraction.Reason;
        document.PageCount = extraction.Pages.Count;
        // The file was read anew, so it changed: a scan is recognized again.
        document.Ocr = null;
    }

    // One transaction per document, so a failure leaves no document with half its pages.
    // Null pages keep the text and only rebuild the search vector, whose designation and title parts may have changed.
    private async Task WriteAsync(Document document, IReadOnlyList<string>? pages, CancellationToken cancellationToken)
    {
        if (pages is not null)
        {
            // The passages go with the pages; the third phase makes them anew.
            document.EmbeddingModel = null;
        }
        if (this.database.Entry(document).State == EntityState.Detached)
        {
            this.database.Update(document);
            // The scan read the row at its start; an administrator may have set the validity since. The scan never writes it.
            var entry = this.database.Entry(document);
            foreach (var property in Document.ValidityProperties)
            {
                entry.Property(property).IsModified = false;
            }
        }
        await using var transaction = await this.database.Database.BeginTransactionAsync(cancellationToken);
        // Changes are accepted only after the commit: after a rollback the row is still pending and can be saved again.
        await this.database.SaveChangesAsync(false, cancellationToken);
        if (pages is null)
        {
            await this.database.Database.ExecuteSqlRawAsync(
                RefreshSearch,
                [
                    new NpgsqlParameter("document", document.Id.Value),
                    new NpgsqlParameter("designation", (object?)document.Designation ?? DBNull.Value),
                    new NpgsqlParameter("title", document.Title),
                ],
                cancellationToken);
            pages = [];
        }
        else
        {
            await this.database.Database.ExecuteSqlRawAsync(
                "delete from kodex.passages where document_id = @document",
                [new NpgsqlParameter("document", document.Id.Value)],
                cancellationToken);
            await this.database.Database.ExecuteSqlRawAsync(
                "delete from kodex.pages where document_id = @document",
                [new NpgsqlParameter("document", document.Id.Value)],
                cancellationToken);
        }
        for (var from = 0; from < pages.Count; from += PagesPerStatement)
        {
            var batch = pages.Skip(from).Take(PagesPerStatement).ToArray();
            await this.database.Database.ExecuteSqlRawAsync(
                InsertPages,
                [
                    new NpgsqlParameter("document", document.Id.Value),
                    new NpgsqlParameter("designation", (object?)document.Designation ?? DBNull.Value),
                    new NpgsqlParameter("title", document.Title),
                    new NpgsqlParameter("numbers", Enumerable.Range(from + 1, batch.Length).ToArray()),
                    new NpgsqlParameter("texts", batch),
                ],
                cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        this.database.ChangeTracker.Clear();
    }

    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    // PostgreSQL keeps microseconds: a time with more would never compare equal after a round trip.
    private static DateTimeOffset Stamp(DateTime utc) => new(utc.Ticks - utc.Ticks % 10, TimeSpan.Zero);
}

/// <summary>Passes at most <c>limit</c> bytes, written or read, and fails after that.</summary>
internal sealed class LimitedStream : Stream
{
    private readonly Stream inner;
    private long left;

    public LimitedStream(Stream inner, long limit)
    {
        this.inner = inner;
        this.left = limit;
    }

    public override bool CanRead => this.inner.CanRead;

    public override bool CanSeek => false;

    public override bool CanWrite => this.inner.CanWrite;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() => this.inner.Flush();

    public override int Read(byte[] buffer, int offset, int count) => this.Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var read = this.inner.Read(buffer);
        this.Take(read);
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await this.inner.ReadAsync(buffer, cancellationToken);
        this.Take(read);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        this.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => this.Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        this.Take(buffer.Length);
        this.inner.Write(buffer);
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        this.Take(buffer.Length);
        return this.inner.WriteAsync(buffer, cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            this.inner.Dispose();
        }
        base.Dispose(disposing);
    }

    private void Take(int count)
    {
        this.left -= count;
        if (this.left < 0)
        {
            throw new InvalidDataException("More bytes than the limit allows.");
        }
    }
}

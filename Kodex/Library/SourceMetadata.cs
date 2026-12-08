using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kodex.Library;

/// <summary>What the catalogue says about a file. <see cref="Skipped"/> files are not imported.</summary>
public sealed record FileMetadata(string? Designation, string Title, string Section, string? SourceUrl, bool Skipped = false);

/// <summary>
/// Reads <c>_meta/manifest.json</c> (sections and their rows) and <c>_meta/get.json</c> (which file is which row);
/// files outside them (МЧС, СТ РК, strays) get their metadata from a JSON next to them or from the file name.
/// </summary>
public sealed partial class SourceMetadata
{
    // The section of price collections: the estimates are not norms to search in.
    private const string EstimateCollections = "Сборники сметных цен";

    private readonly string folder;
    private readonly ILogger? logger;
    private readonly List<(string Section, Dictionary<int, (string Code, string Title)> Rows)> groups = [];
    private readonly Dictionary<string, (int Group, int Number, string? Url)> files = [];

    private SourceMetadata(string folder, ILogger? logger)
    {
        this.folder = folder;
        this.logger = logger;
    }

    /// <summary>A damaged or unreadable catalogue is logged and ignored: the files are still read, named by their file names.</summary>
    public static SourceMetadata Load(string folder, ILogger? logger = null)
    {
        try
        {
            return Read(folder, logger);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or IOException or UnauthorizedAccessException)
        {
            // Only our corpus has _meta; failing every scan for it would stop the whole library.
            logger?.LogWarning(e, "The catalogue in _meta could not be read and is ignored");
            return new SourceMetadata(folder, logger);
        }
    }

    private static SourceMetadata Read(string folder, ILogger? logger)
    {
        var metadata = new SourceMetadata(folder, logger);
        var manifest = Path.Combine(folder, "_meta", "manifest.json");
        if (File.Exists(manifest))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifest));
            foreach (var group in document.RootElement.EnumerateArray())
            {
                var rows = new Dictionary<int, (string, string)>();
                foreach (var row in group.GetProperty("rows").EnumerateArray())
                {
                    rows[row.GetProperty("n").GetInt32()] = (Text(row, "code") ?? "", Text(row, "title") ?? "");
                }
                metadata.groups.Add((Text(group, "g") ?? "", rows));
            }
        }
        foreach (var name in new[] { "get.json", "recovered.json" })
        {
            var path = Path.Combine(folder, "_meta", name);
            if (!File.Exists(path))
            {
                continue;
            }
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            // recovered.json holds one entry, get.json a list.
            var entries = document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement.EnumerateArray().ToList() : [document.RootElement];
            foreach (var entry in entries)
            {
                if (Text(entry, "file") is { } file)
                {
                    metadata.files[Normal(file)] = (entry.GetProperty("g").GetInt32(), entry.GetProperty("n").GetInt32(), Text(entry, "url"));
                }
            }
        }
        return metadata;
    }

    public FileMetadata For(string path)
    {
        var relative = Normal(Path.GetRelativePath(this.folder, path));
        var section = relative.Contains('/') ? relative[..relative.IndexOf('/')] : "";
        var stem = Path.GetFileNameWithoutExtension(path);

        if (this.files.TryGetValue(relative, out var entry))
        {
            if (entry.Group < this.groups.Count && this.groups[entry.Group].Section.StartsWith(EstimateCollections, StringComparison.Ordinal))
            {
                return new FileMetadata(null, "", section, null, true);
            }
            if (entry.Group < this.groups.Count)
            {
                var (name, rows) = this.groups[entry.Group];
                if (rows.TryGetValue(entry.Number, out var row))
                {
                    var designation = Designations.Parse(row.Code) ?? Designations.Parse(row.Title) ?? Designations.Parse(TitleFromName(stem));
                    var title = row.Title != "" ? row.Title : Rest(TitleFromName(stem), designation);
                    return new FileMetadata(designation, Titles.Readable(title, designation), name, entry.Url);
                }
            }
        }
        // Numbered "13 …" is the estimate section even for files the downloader never listed.
        if (Regex.IsMatch(section, @"^13\s") || section.Contains(EstimateCollections, StringComparison.Ordinal))
        {
            return new FileMetadata(null, "", section, null, true);
        }
        var named = TitleFromName(stem);
        var sidecar = this.ReadSidecar(path, stem);
        var found = sidecar?.Designation ?? Designations.Parse(named);
        return new FileMetadata(found, sidecar?.Title ?? Titles.Readable(Rest(named, found), found), sidecar?.Section ?? section, null);
    }

    /// <summary>
    /// A file of an archive with several: the archive's title alone would make them all look the same in a list.
    /// Under a designation the file's name is added to the title, otherwise it is the title.
    /// </summary>
    public static FileMetadata ForEntry(FileMetadata archive, string entry)
    {
        var name = Path.GetFileNameWithoutExtension(entry.Replace('\\', '/').Split('/')[^1]).Replace('_', ' ').Trim();
        if (name == "")
        {
            return archive;
        }
        if (archive.Designation is not null)
        {
            return archive with { Title = $"{archive.Title} ({name})" };
        }
        var designation = Designations.Parse(name);
        return archive with { Designation = designation, Title = Titles.Readable(Rest(name, designation), designation) };
    }

    // "ГОСТ 26633-2015 Бетоны тяжёлые" -> "Бетоны тяжёлые": the title is what follows the designation, as in the catalogue,
    // so a client showing "designation — title" does not repeat it. A name that is only a designation stays whole.
    private static string Rest(string name, string? designation) =>
        designation is not null && name.StartsWith(designation, StringComparison.Ordinal)
        && name[designation.Length..].Trim(' ', '.', ',', '-', '–', '—') is { Length: > 0 } rest ? rest : name;

    // A JSON next to the file (<file name>.json or <stem>.json) or in its _meta (<stem>.json, or <id>.json for "001 <id> title").
    private (string? Designation, string? Title, string? Section)? ReadSidecar(string path, string stem)
    {
        var directory = Path.GetDirectoryName(path)!;
        var id = stem.Split(' ', 3) is { Length: > 1 } parts ? parts[1] : "";
        foreach (var candidate in new[] { path + ".json", Path.Combine(directory, stem + ".json"), Path.Combine(directory, "_meta", stem + ".json"), Path.Combine(directory, "_meta", id + ".json") })
        {
            if (!File.Exists(candidate))
            {
                continue;
            }
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(candidate, Encoding.UTF8));
                var root = document.RootElement;
                // An empty field is one the catalogue did not fill: the file name gives it instead.
                var found = (Designation: Filled(root, "designation"), Title: Filled(root, "title_ru") ?? Filled(root, "title"), Section: Filled(root, "section"));
                if (found.Designation is not null || found.Title is not null || found.Section is not null)
                {
                    return found;
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                // A damaged sidecar is no reason to lose the file: the name is the fallback.
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Nor one that cannot be read now (no permission, locked, gone since File.Exists): it is outside the per-file isolation.
                this.logger?.LogWarning(e, "Sidecar {Sidecar} could not be read and is ignored", candidate);
            }
        }
        return null;
    }

    // "001 V2100023632 Title" or "128 СН РК 3.04-11-2013 Title" -> without the running number (and the act id).
    private static string TitleFromName(string stem) => LeadingNumber().Replace(stem, "").Trim();

    [GeneratedRegex(@"^\d+\s+([A-Z]\d{6,}\s+)?")]
    private static partial Regex LeadingNumber();

    // Without NUL, which JSON may carry and PostgreSQL text may not.
    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Replace("\0", "") : null;

    private static string? Filled(JsonElement element, string name) => Text(element, name) is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static string Normal(string path) => path.Replace('\\', '/').TrimStart('.', '/').Normalize(NormalizationForm.FormC);
}

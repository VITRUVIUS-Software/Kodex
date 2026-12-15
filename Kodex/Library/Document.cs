using Kodex.Platform;

namespace Kodex.Library;

/// <summary>A file of the library, or a file inside a ZIP there, and what is known about it. Identified by <see cref="Path"/> and <see cref="Entry"/>.</summary>
public sealed class Document
{
    public const string Indexed = Extraction.Indexed;
    public const string Scan = Extraction.Scan;
    public const string Unsupported = Extraction.Unsupported;
    public const string Missing = "missing";

    // Validity: whether the norm is in force, set by an administrator or taken from another Kodex (the catalogues carry none); the scanner never touches it.
    public const string InForce = "in-force";
    public const string Replaced = "replaced";
    public const string Withdrawn = "withdrawn";
    public const int ReplacedByLength = 200;
    public const int ValidityNoteLength = 500;

    /// <summary>The columns of validity: a scan never writes them, a mark here always writes them all.</summary>
    internal static readonly string[] ValidityProperties =
        [nameof(Validity), nameof(ReplacedBy), nameof(ValidityNote), nameof(ValiditySetBy), nameof(ValiditySetAt), nameof(ValiditySynced)];

    // Ocr: whether a scan was recognized; null until tried, and again whenever the file is read anew.
    public const string OcrDone = "done";
    public const string OcrFailed = "failed";

    public Id Id { get; init; }

    /// <summary>Relative to the library, with "/".</summary>
    public string Path { get; init; } = "";

    /// <summary>The name inside the ZIP at <see cref="Path"/>; null for a plain file.</summary>
    public string? Entry { get; init; }

    /// <summary>As printed in the catalogue, e.g. "СП РК 2.02-101-2022"; null when the file has none.</summary>
    public string? Designation { get; set; }

    /// <summary>The designation without spelling noise, see <see cref="Designations.Key"/>.</summary>
    public string? DesignationKey { get; set; }

    public string Title { get; set; } = "";

    public string Section { get; set; } = "";

    public string? SourceUrl { get; set; }

    /// <summary>pdf, docx, doc, html, zip, rar, or unknown.</summary>
    public string Format { get; set; } = "";

    public string Status { get; set; } = Indexed;

    /// <summary>Why the text could not be read, for scan and unsupported.</summary>
    public string? Reason { get; set; }

    public string Sha256 { get; set; } = "";

    /// <summary>Size and time of the file on disk (the archive's, for an entry): unchanged means not read again.</summary>
    public long Size { get; set; }

    public DateTimeOffset Modified { get; set; }

    public int PageCount { get; set; }

    public DateTimeOffset IndexedAt { get; set; }

    /// <summary>Null: not tried; <see cref="OcrDone"/>: the text was recognized from pictures and may have errors; <see cref="OcrFailed"/>: tried, <see cref="Reason"/> says why it did not work.</summary>
    public string? Ocr { get; set; }

    /// <summary>The model whose vectors the passages have (<see cref="Embeddings.Model"/>); null while the document has none.</summary>
    public string? EmbeddingModel { get; set; }

    /// <summary><see cref="InForce"/>, <see cref="Replaced"/> or <see cref="Withdrawn"/>; not <see cref="Status"/>, which is about the text.</summary>
    public string Validity { get; set; } = InForce;

    /// <summary>The designation of the document that replaces this one, as an administrator typed it; only when <see cref="Replaced"/>.</summary>
    public string? ReplacedBy { get; set; }

    public string? ValidityNote { get; set; }

    public Id? ValiditySetBy { get; set; }

    public DateTimeOffset? ValiditySetAt { get; set; }

    /// <summary>The validity came from the source instance (<see cref="ValiditySync"/>), not from an administrator here.</summary>
    public bool ValiditySynced { get; set; }
}

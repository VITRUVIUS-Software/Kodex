using System.Globalization;
using System.Text;

namespace Kodex.Library;

/// <summary>What a scan did. <see cref="Error"/> is set when it did nothing, e.g. <c>library-unavailable</c>.</summary>
public sealed record ScanSummary(int Indexed, int Unchanged, int Scans, int Unsupported, int Missing, string? Error)
{
    public const int MaxUnlisted = 50;

    /// <summary>Folders, relative to the library ("." is the root), whose listing broke off or could not be opened: files there may be unseen. Sorted, at most <see cref="MaxUnlisted"/>.</summary>
    public IReadOnlyList<string> Unlisted { get; init; } = [];

    /// <summary>Scans whose text was recognized in this scan, and those tried without success.</summary>
    public int Recognized { get; init; }

    public int Unrecognized { get; init; }

    /// <summary>Documents whose passages were embedded in this scan.</summary>
    public int Embedded { get; init; }

    // The log line shows the folders, not the list's type name.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append(CultureInfo.InvariantCulture, $"Indexed = {this.Indexed}, Unchanged = {this.Unchanged}, Scans = {this.Scans}, Unsupported = {this.Unsupported}, Missing = {this.Missing}, Recognized = {this.Recognized}, Unrecognized = {this.Unrecognized}, Embedded = {this.Embedded}, Error = {this.Error}, Unlisted = [{string.Join(", ", this.Unlisted)}]");
        return true;
    }
}

/// <summary>The scan now running, if any, and the last one. One per service: the timer and a manual scan never overlap.</summary>
public sealed class ScanState
{
    private readonly Lock gate = new();
    private readonly TimeProvider time;

    public ScanState(TimeProvider time)
    {
        this.time = time;
    }

    public bool Running { get; private set; }

    /// <summary>Files found in the library; the scanner sets it with <see cref="Done"/> and <see cref="Current"/> as it goes.</summary>
    public int Total { get; set; }

    public int Done { get; set; }

    /// <summary>The file being read, relative to the library.</summary>
    public string? Current { get; set; }

    /// <summary>True once the files are read and the scans are being recognized; <see cref="Current"/> is then the document, <see cref="Page"/> of <see cref="Pages"/> its page.</summary>
    public bool Recognizing { get; set; }

    /// <summary>True once the scans are done and documents are being embedded for search by meaning; <see cref="Current"/> is then the document, <see cref="Page"/> of <see cref="Pages"/> its place among those to embed.</summary>
    public bool Embedding { get; set; }

    public int Page { get; set; }

    public int Pages { get; set; }

    public DateTimeOffset? StartedAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    public ScanSummary? Last { get; private set; }

    /// <summary>When the timer scans next; null while it is off. A manual scan does not move it.</summary>
    public DateTimeOffset? NextAt { get; set; }

    /// <summary>False when a scan is already running; otherwise the caller owns the scan and must call <see cref="Finish"/>.</summary>
    public bool TryStart()
    {
        lock (this.gate)
        {
            if (this.Running)
            {
                return false;
            }
            this.Running = true;
            this.StartedAt = this.time.GetUtcNow();
            this.Total = 0;
            this.Done = 0;
            this.Current = null;
            this.Recognizing = false;
            this.Embedding = false;
            this.Page = 0;
            this.Pages = 0;
            return true;
        }
    }

    public void Finish(ScanSummary summary)
    {
        lock (this.gate)
        {
            this.Running = false;
            this.FinishedAt = this.time.GetUtcNow();
            this.Last = summary;
            this.Current = null;
            this.Recognizing = false;
            this.Embedding = false;
        }
    }
}

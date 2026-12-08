using Kodex.Platform;

namespace Kodex.Marks;

/// <summary>A quote marked on a page of a document, with a note, shared as its owner chooses.</summary>
public sealed class Mark : IShared
{
    public const int QuoteLength = 2000;
    public const int NoteLength = 4000;

    public Id Id { get; init; } = Id.New();

    /// <summary>Kept when the document goes missing: it may come back.</summary>
    public Id DocumentId { get; init; }

    public int Page { get; init; }

    public string Quote { get; init; } = "";

    public string? Note { get; set; }

    public Id OwnerId { get; init; }

    // A mark always has an owner; only packs «для всех» have none.
    Id? IShared.OwnerId => this.OwnerId;

    public string Visibility { get; set; } = Kodex.Visibility.Private;

    /// <summary>Who sees it when <see cref="Visibility"/> is <see cref="Kodex.Visibility.People"/>; empty otherwise.</summary>
    public Id[] SharedWith { get; set; } = [];

    /// <inheritdoc />
    public Id? OrganizationId { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }
}

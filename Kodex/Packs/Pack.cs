using Kodex.Platform;

namespace Kodex.Packs;

/// <summary>A named set of documents a person may use; Studio reads the packs to know which.</summary>
public sealed class Pack : IShared
{
    public const int NameLength = 120;

    public Id Id { get; init; } = Id.New();

    public string Name { get; set; } = "";

    /// <summary>Null for a pack «для всех» (<see cref="Kodex.Visibility.Everyone"/>): it belongs to the administrators, not to one person.</summary>
    public Id? OwnerId { get; init; }

    public string Visibility { get; set; } = Kodex.Visibility.Private;

    /// <summary>Who sees it when <see cref="Visibility"/> is <see cref="Kodex.Visibility.People"/>; empty otherwise.</summary>
    public Id[] SharedWith { get; set; } = [];

    /// <inheritdoc />
    public Id? OrganizationId { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A document in a pack.</summary>
public sealed class PackDocument
{
    public Id PackId { get; init; }

    /// <summary>Kept when the document goes missing: the pack shows it as missing, and it may come back.</summary>
    public Id DocumentId { get; init; }

    public Id AddedBy { get; init; }

    public DateTimeOffset AddedAt { get; init; }
}

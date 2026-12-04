using Kodex.Platform;

namespace Kodex.Marks;

/// <summary>A document a person keeps at hand.</summary>
public sealed class Favorite
{
    public Id PersonId { get; init; }

    public Id DocumentId { get; init; }

    public DateTimeOffset AddedAt { get; init; }
}

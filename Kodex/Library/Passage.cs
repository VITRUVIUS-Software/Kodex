using Kodex.Platform;
using Pgvector;

namespace Kodex.Library;

/// <summary>A part of a page (<see cref="Passages.Split"/>) with its vector, for search by meaning. Number counts from 1 within the page.</summary>
public sealed class Passage
{
    public Id DocumentId { get; init; }

    public int Page { get; init; }

    public int Number { get; init; }

    public string Text { get; init; } = "";

    public Vector Embedding { get; set; } = null!;
}

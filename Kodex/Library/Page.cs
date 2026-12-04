using Kodex.Platform;
using NpgsqlTypes;

namespace Kodex.Library;

/// <summary>One page of a PDF, or one ~3000-character part of a text document. <see cref="Search"/> is filled by the database at insert.</summary>
public sealed class Page
{
    public Id DocumentId { get; init; }

    public int Number { get; init; }

    public string Text { get; init; } = "";

    public NpgsqlTsVector Search { get; init; } = null!;
}

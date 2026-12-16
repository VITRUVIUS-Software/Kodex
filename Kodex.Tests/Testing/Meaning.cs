using Kodex.Library;

namespace Kodex.Tests.Testing;

/// <summary>
/// Stands in for the model: each word is a direction (its hash among 384), a text the normalized sum of its words, so texts
/// that share words are close. <see cref="Synonyms"/> give words of one meaning one direction: a query can then be near a page it shares no word with.
/// </summary>
public static class Meaning
{
    public static readonly Dictionary<string, string> Synonyms = new()
    {
        ["кубы"] = "образцы",
        ["хранят"] = "выдерживать",
        ["крепость"] = "прочность",
        ["сберегают"] = "выдерживать",
    };

    /// <summary>The service's model replaced by this one, for search and for the scan; <paramref name="nearness"/> as <see cref="Library.Embeddings.Nearness"/>.</summary>
    public static Embeddings Embeddings(double nearness = 0) => new(Of, nearness);

    public static float[][] Of(IReadOnlyList<string> texts) => texts.Select(Vector).ToArray();

    public static float[] Vector(string text)
    {
        var vector = new float[Library.Embeddings.Dimensions];
        foreach (var word in text.ToLowerInvariant().Split([' ', '\n', '.', ',', ':', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            // Stable within the test process, which is also the service's.
            vector[(int)((uint)Synonyms.GetValueOrDefault(word, word).GetHashCode() % (uint)vector.Length)] += 1;
        }
        var length = MathF.Sqrt(vector.Sum(v => v * v));
        return length == 0 ? vector : vector.Select(v => v / length).ToArray();
    }
}

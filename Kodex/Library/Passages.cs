using System.Text;
using System.Text.RegularExpressions;

namespace Kodex.Library;

/// <summary>A page cut into passages for the model: whole lines (a paragraph of a text document, a line of a PDF) while they fit, then sentences, then words.</summary>
public static partial class Passages
{
    public const int MaxLength = 1000;

    /// <summary>Passages of at most <see cref="MaxLength"/> characters, in page order, none empty, no overlap.</summary>
    public static IReadOnlyList<string> Split(string pageText)
    {
        // Each piece fits alone; the separator is what joins it to the piece before.
        var pieces = new List<(string Separator, string Text)>();
        foreach (var line in pageText.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            if (line.Length <= MaxLength)
            {
                pieces.Add(("\n", line));
                continue;
            }
            var separator = "\n";
            foreach (var sentence in Sentence().Split(line))
            {
                var parts = sentence.Length <= MaxLength ? [sentence] : Words(sentence);
                foreach (var part in parts)
                {
                    pieces.Add((separator, part));
                    separator = " ";
                }
            }
        }
        var passages = new List<string>();
        var passage = new StringBuilder();
        foreach (var (separator, text) in pieces)
        {
            if (passage.Length > 0 && passage.Length + separator.Length + text.Length > MaxLength)
            {
                passages.Add(passage.ToString());
                passage.Clear();
            }
            passage.Append(passage.Length > 0 ? separator : "").Append(text);
        }
        if (passage.Length > 0)
        {
            passages.Add(passage.ToString());
        }
        return passages;
    }

    // Words, and a word longer than a passage in pieces (a surrogate pair is never cut).
    private static IEnumerable<string> Words(string sentence)
    {
        foreach (var word in sentence.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            for (var from = 0; from < word.Length;)
            {
                var length = Math.Min(MaxLength, word.Length - from);
                if (length < word.Length - from && char.IsHighSurrogate(word[from + length - 1]))
                {
                    length--;
                }
                yield return word.Substring(from, length);
                from += length;
            }
        }
    }

    [GeneratedRegex(@"(?<=[.!?…;])\s+")]
    private static partial Regex Sentence();
}

using System.Text.RegularExpressions;

namespace Kodex.Library;

/// <summary>Makes a catalogue title easy to read in a list: no second designation, no shouting.</summary>
public static partial class Titles
{
    private const int LongWord = 5;

    // Words in capitals that stay so: a short one is an abbreviation more often than not, a preposition or a common noun is not.
    private static readonly HashSet<string> shortWords = new(StringComparer.Ordinal)
    {
        "А", "В", "И", "К", "О", "С", "У", "ДО", "ЗА", "ИЗ", "ИХ", "НА", "НЕ", "ОБ", "ОТ", "ПО", "БЕЗ", "ГАЗ", "ДЛЯ", "ДОМ", "ИЛИ", "НАД", "ПОД", "ПРИ", "ПРО", "ТОМ", "ШУМ",
    };

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Word();

    [GeneratedRegex(@"\bреспублик(?=\p{L}*\s+казахстан)|\bказахстан")]
    private static partial Regex Country();

    /// <summary>"МСН 2.04-02-2004 ТЕПЛОВАЯ ЗАЩИТА ЗДАНИЙ" with that designation → "Тепловая защита зданий".</summary>
    public static string Readable(string title, string? designation)
    {
        title = title.Trim();
        if (designation is not null && title.StartsWith(designation, StringComparison.Ordinal)
            && title[designation.Length..].Trim(' ', '*', '.', ',', '-', '–', '—') is { Length: > 0 } rest)
        {
            title = rest;
        }
        if (title.Contains('»') && !title.Contains('«'))
        {
            // "Строительная климатология»(изм 13.05.25)": half a pair of quotes, as the catalogue has it.
            title = title.Replace("»(", " (").Replace("»", "").Trim();
        }
        // Shouting starts at the first word; one abbreviation inside an ordinary title is left alone.
        var words = Word().Matches(title);
        if (words.Count == 0 || !Capitals(words[0].Value) || !words.Any(w => w.Length >= LongWord && Capitals(w.Value)))
        {
            return title;
        }
        var quiet = Word().Replace(title, word => Lowered(word.Value) ? Cased(title, word) : word.Value);
        return Country().Replace(quiet, found => char.ToUpperInvariant(found.Value[0]) + found.Value[1..]);
    }

    // "АГСК" is the one four-letter abbreviation of the catalogue; its other four-letter words are nouns ("СЕТИ", "ТРУБ").
    private static bool Lowered(string word) =>
        Capitals(word) && (shortWords.Contains(word) || (word.Length >= 4 && word != "АГСК" && word.Any(c => "АЕЁИОУЫЭЮЯ".Contains(c))));

    // At the start and after a full stop a sentence begins.
    private static string Cased(string title, Match word)
    {
        var lower = word.Value.ToLowerInvariant();
        var before = title[..word.Index].TrimEnd(' ', '«', '"', '(');
        return before.Length == 0 || before[^1] == '.' ? char.ToUpperInvariant(lower[0]) + lower[1..] : lower;
    }

    private static bool Capitals(string word) => word.All(char.IsUpper) && word.Any(c => c is >= 'А' and <= 'Я' or 'Ё');
}

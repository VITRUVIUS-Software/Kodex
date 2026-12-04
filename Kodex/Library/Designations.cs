using System.Text.RegularExpressions;

namespace Kodex.Library;

public static partial class Designations
{
    // Latin letters that look like Cyrillic ones: catalogues mix them ("CП РК").
    private const string Latin = "cpkheotamxb";
    private const string Cyrillic = "сркнеотамхв";

    // Longest first: "ткcн рк" before "тк". The title is folded first, so "ISO" arrives as "isо" (Latin o became Cyrillic)
    // and "EN" as "еn". "сто" may be followed by letters after a dash ("СТО-КЖ-04"), not only digits.
    // A national standard may adopt another one: "СП РК EN …", "СТ РК ISO …", "СТ РК ГОСТ Р …".
    [GeneratedRegex(@"^\s*(снип\s+рк|тксн\s+рк|нзтп\s+рк|сп\s+рк|сн\s+рк|нтп\s+рк|рдс\s+рк|ст\s+рк|мсн|мсп|тк)(?:\s+(?:[еe][nн]|is[оo]|гост(?:\s+р)?))?\s+\d[\d.\-–—/:]*\d"
        + @"|^\s*(?:гост(?:\s+(?:р|is[оo]|[еe]n))?|снип|сп|is[оo]|[еe]n|сто(?:-[а-яё]{1,6})*)[\s\-]+\d[\d.\-–—/:]*\d")]
    private static partial Regex Head();

    [GeneratedRegex(@"[\s–—-]+")]
    private static partial Regex Separators();

    /// <summary>Lower case, Latin look-alikes folded into Cyrillic, spaces and dashes into one "-".</summary>
    public static string Key(string designation) => Separators().Replace(Fold(designation).Trim(), "-");

    /// <summary>The designation at the start of a title ("СП РК 2.02-101-2022 Пожарная…"), or null.</summary>
    public static string? Parse(string title)
    {
        // Folding keeps every position, so the match maps back onto the original text.
        var match = Head().Match(Fold(title));
        return match.Success ? title.Substring(match.Index, match.Length).Trim() : null;
    }

    private static string Fold(string text)
    {
        var chars = text.ToLowerInvariant().ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var at = Latin.IndexOf(chars[i], StringComparison.Ordinal);
            if (at >= 0)
            {
                chars[i] = Cyrillic[at];
            }
        }
        return new string(chars);
    }
}

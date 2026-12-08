using Kodex.Library;

namespace Kodex.Tests;

public sealed class DesignationsTests
{
    [Theory]
    [InlineData("ГОСТ 26633-2015 Бетоны тяжёлые", "ГОСТ 26633-2015")]
    [InlineData("ГОСТ Р 52085-2003 Опалубка", "ГОСТ Р 52085-2003")]
    [InlineData("ГОСТ ISO 6892-1-2015 Металлы", "ГОСТ ISO 6892-1-2015")]
    [InlineData("ISO 9001:2015 Quality", "ISO 9001:2015")]
    [InlineData("EN 1992-1-1:2004 Eurocode 2", "EN 1992-1-1:2004")]
    [InlineData("СНиП 2.01.07-85 Нагрузки", "СНиП 2.01.07-85")]
    [InlineData("СП 63.13330.2018 Бетонные конструкции", "СП 63.13330.2018")]
    [InlineData("СТО-КЖ-04 Армирование колонн", "СТО-КЖ-04")]
    [InlineData("СТО 12345678-001-2020 Стандарт организации", "СТО 12345678-001-2020")]
    [InlineData("СП РК 2.02-101-2022 Пожарная безопасность", "СП РК 2.02-101-2022")]
    [InlineData("СТ РК ISO 9001-2015 Системы менеджмента качества", "СТ РК ISO 9001-2015")]
    [InlineData("СТ РК ГОСТ Р 52085-2003 Опалубка", "СТ РК ГОСТ Р 52085-2003")]
    [InlineData("Пояснительная записка", null)]
    // Ported from Kaska.Cloud.
    [InlineData("CП РК EN 1992-1-1:2004/2011 Проектирование", "CП РК EN 1992-1-1:2004/2011")]
    [InlineData("СНиП РК 3.02-43-2007* Здания", "СНиП РК 3.02-43-2007")]
    [InlineData("ТКСН РК 1.2-3-2020 Карта", "ТКСН РК 1.2-3-2020")]
    [InlineData("Об утверждении Правил", null)]
    public void Parse_finds_the_designation_at_the_start(string title, string? expected) =>
        Assert.Equal(expected, Designations.Parse(title));

    [Theory]
    [InlineData("МСН 2.04-02-2004 ТЕПЛОВАЯ ЗАЩИТА ЗДАНИЙ", "МСН 2.04-02-2004", "Тепловая защита зданий")]
    [InlineData("МСН 2.02-05-2000* СТОЯНКИ АВТОМОБИЛЕЙ", "МСН 2.02-05-2000", "Стоянки автомобилей")]
    [InlineData("ПРОЕКТИРОВАНИЕ СТАЛЬНЫХ КОНСТРУКЦИЙ Часть 1-2. Общие правила", "СП РК EN 1993-1-2", "Проектирование стальных конструкций Часть 1-2. Общие правила")]
    [InlineData("СТРОИТЕЛЬНАЯ ТЕРМИНОЛОГИЯ. ТЕХНОЛОГИЯ И ОРГАНИЗАЦИЯ ДЛЯ ЖКХ", null, "Строительная терминология. Технология и организация для ЖКХ")]
    [InlineData("Строительная климатология»(изм 13.05.25_71_НҚ)", "СП РК 2.04-01-2017", "Строительная климатология (изм 13.05.25_71_НҚ)")]
    [InlineData("ПРАВИЛА РЕСПУБЛИКИ КАЗАХСТАН", null, "Правила Республики Казахстан")]
    [InlineData("АГСК-1. ПЕРЕЧЕНЬ нормативных правовых актов", null, "АГСК-1. Перечень нормативных правовых актов")]
    [InlineData("Методика института КАЗНИИСА для МЧС", null, "Методика института КАЗНИИСА для МЧС")]
    [InlineData("ГОСТ 26633-2015", "ГОСТ 26633-2015", "ГОСТ 26633-2015")]
    public void Titles_are_readable(string title, string? designation, string expected) =>
        Assert.Equal(expected, Titles.Readable(title, designation));

    [Fact]
    public void Key_folds_latin_lookalikes_and_spaces()
    {
        Assert.Equal(Designations.Key("сп рк 2.02-101-2022"), Designations.Key("CП РК 2.02-101-2022"));
        Assert.Equal("сп-рк-2.02-101-2022", Designations.Key("CП  РК 2.02-101-2022"));
        Assert.Equal(Designations.Key("ст рк 1-2020"), Designations.Key("CT PK 1–2020"));
        Assert.Equal(Designations.Key("СП РК 2.02-101-2022"), Designations.Key("СП РК 2.02 - 101 – 2022"));
    }
}

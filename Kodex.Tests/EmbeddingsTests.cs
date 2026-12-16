using System.Text.Json;
using Kodex.Library;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kodex.Tests;

public sealed class EmbeddingsTests
{
    // The model files, outside git: KODEX_TEST_MODEL, else next to the tests as in the image (/app/model).
    private static readonly string Folder = Environment.GetEnvironmentVariable("KODEX_TEST_MODEL") ?? Path.Combine(AppContext.BaseDirectory, "model");

    private static readonly Embeddings Model = new(Folder, NullLogger<Embeddings>.Instance);

    // From dev/e5-reference.py: the ids the original tokenizer gives, <s> and </s> included.
    private static readonly int[] RussianIds = [0, 154977, 4558, 98935, 59, 71111, 1343, 49, 41614, 103, 66538, 695, 131024, 13617, 1372, 649, 14160, 5, 2];
    private static readonly int[] KazakhIds = [0, 16832, 18149, 104585, 77213, 77962, 1584, 14736, 205, 743, 79162, 15701, 48913, 151725, 6, 67137, 66505, 1908, 5, 2];
    private static readonly int[] DesignationIds = [0, 68827, 6, 60254, 103932, 27495, 44141, 74790, 4, 3707, 5, 63708, 2];
    // No-break space, №, —, ≥, ±, °C, ², «»: SentencePiece normalizes them before cutting.
    private static readonly int[] SignsIds = [0, 438, 190, 292, 75732, 9296, 6, 220884, 714, 1435, 23895, 440, 808, 2203, 387, 6, 38405, 116, 16207, 441, 4, 143862, 106, 3204, 304, 4, 94, 1709, 167, 2];

    // The image has the int8 model with reduced range; against the original's vectors it measured 0.9949 to 0.9971 (fp32: 1.0000).
    private const double MinCosine = 0.99;

    public static TheoryData<int> Texts => [0, 1, 2, 3];

    private static readonly JsonElement[] Reference = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "e5-reference.json")))
        .RootElement.GetProperty("texts").EnumerateArray().ToArray();

    [Fact]
    public void Split_keeps_paragraphs_whole()
    {
        var first = Words("абзац", 120);
        var second = Words("раздел", 120);

        Assert.Equal([first, second], Passages.Split($"{first}\n\n{second}"));
        Assert.Equal(["Первый абзац.\nВторой абзац."], Passages.Split("  Первый абзац.\n\n\n  Второй абзац.  "));
    }

    [Fact]
    public void Split_cuts_a_long_paragraph_at_sentences()
    {
        var sentences = Enumerable.Range(1, 5).Select(n => Words($"предложение{n}", 30) + ".").ToList();

        var passages = Passages.Split(string.Join(" ", sentences));

        Assert.True(passages.Count > 1);
        Assert.All(passages, p => Assert.InRange(p.Length, 1, Passages.MaxLength));
        // No sentence is cut: each passage is whole sentences.
        Assert.All(passages, p => Assert.EndsWith(".", p));
        Assert.Equal(string.Join(" ", sentences), string.Join(" ", passages));
    }

    [Fact]
    public void Split_cuts_a_long_sentence_at_words_and_a_long_word_anywhere()
    {
        var sentence = Words("слово", 400);
        var word = new string('ж', 2500);

        var passages = Passages.Split(sentence + "\n\n" + word);

        Assert.All(passages, p => Assert.InRange(p.Length, 1, Passages.MaxLength));
        Assert.Equal(sentence.Split(' '), string.Join(" ", passages.Where(p => !p.StartsWith('ж'))).Split(' '));
        Assert.Equal(word, string.Concat(passages.Where(p => p.StartsWith('ж'))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \n\n \t ")]
    public void Split_of_an_empty_page_is_nothing(string text)
    {
        Assert.Empty(Passages.Split(text));
    }

    [Fact]
    public void Tokens_are_those_of_the_original()
    {
        Assert.SkipUnless(Model.Available, "no model files: set KODEX_TEST_MODEL to a folder with model.onnx and sentencepiece.bpe.model");

        Assert.Equal(RussianIds, Model.Ids(Reference[0].GetProperty("text").GetString()!));
        Assert.Equal(KazakhIds, Model.Ids(Reference[1].GetProperty("text").GetString()!));
        Assert.Equal(DesignationIds, Model.Ids(Reference[2].GetProperty("text").GetString()!));
        Assert.Equal(SignsIds, Model.Ids(Reference[3].GetProperty("text").GetString()!));
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void Vectors_are_those_of_the_original(int text)
    {
        Assert.SkipUnless(Model.Available, "no model files: set KODEX_TEST_MODEL to a folder with model.onnx and sentencepiece.bpe.model");
        var reference = Reference[text];
        var words = reference.GetProperty("text").GetString()!;

        var query = Model.Query(words);
        var passage = Model.Passages([words])[0];

        Assert.Equal(Embeddings.Dimensions, query.Length);
        Assert.InRange(Cosine(query, reference.GetProperty("query")), MinCosine, 1.0001);
        Assert.InRange(Cosine(passage, reference.GetProperty("passage")), MinCosine, 1.0001);
        // Normalized, so the database's cosine distance is the whole comparison.
        Assert.Equal(1, Math.Sqrt(query.Sum(v => (double)v * v)), 3);
    }

    [Fact]
    public void Long_text_is_cut_at_512_tokens()
    {
        Assert.SkipUnless(Model.Available, "no model files: set KODEX_TEST_MODEL to a folder with model.onnx and sentencepiece.bpe.model");

        var ids = Model.Ids(Words("бетон", 2000));

        Assert.Equal(512, ids.Length);
        Assert.Equal((0, 2), (ids[0], ids[^1]));
        Assert.Equal(Embeddings.Dimensions, Model.Passages([Words("бетон", 2000), "кладка"])[0].Length);
    }

    [Fact]
    public async Task Dispose_waits_for_the_run_under_way()
    {
        Assert.SkipUnless(Model.Available, "no model files: set KODEX_TEST_MODEL to a folder with model.onnx and sentencepiece.bpe.model");
        var model = new Embeddings(Folder, NullLogger<Embeddings>.Instance);
        var texts = Enumerable.Repeat(Words("бетон", 150), 16).ToList();

        var run = Task.Run(() => model.Passages(texts));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        model.Dispose();

        Assert.Equal(16, (await run).Length);
        Assert.Throws<ObjectDisposedException>(() => model.Query("бетон"));
    }

    private static string Words(string word, int count) => string.Join(" ", Enumerable.Repeat(word, count));

    private static double Cosine(float[] vector, JsonElement reference)
    {
        var other = reference.EnumerateArray().Select(v => v.GetDouble()).ToArray();
        var dot = vector.Select((v, i) => v * other[i]).Sum();
        return dot / Math.Sqrt(vector.Sum(v => (double)v * v)) / Math.Sqrt(other.Sum(v => v * v));
    }
}

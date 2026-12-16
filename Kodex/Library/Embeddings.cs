using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.Tokenizers;

namespace Kodex.Library;

/// <summary>
/// multilingual-e5-small in the process: a text to 384 numbers, near for texts of near meaning. The files come with the image;
/// without them (a developer machine) it is not <see cref="Available"/> and search is by words alone.
/// </summary>
public sealed class Embeddings : IDisposable
{
    /// <summary>What <see cref="Document.EmbeddingModel"/> says; a new name makes the next scan embed every document again.</summary>
    public const string Model = "multilingual-e5-small-int8-reduce-range";
    public const int Dimensions = 384;
    public const string ModelFile = "model.onnx";
    public const string VocabularyFile = "sentencepiece.bpe.model";
    /// <summary>
    /// How near a passage must be to a query to bring its page by meaning alone; a page the words found needs none. On the norms the
    /// pages of a query that has them start at 0.86 (the 10th of 15 lab questions), queries about nothing end at 0.855 ("asdfgh qwerty").
    /// </summary>
    public const double Near = 0.86;

    private const int MaxTokens = 512;
    // XLM-R ids: its own four first, then SentencePiece's pieces one up (SentencePiece's <unk> 0 is XLM-R's 3).
    private const int Begin = 0;
    private const int Pad = 1;
    private const int End = 2;
    private const int Unknown = 3;

    private readonly InferenceSession? session;
    private readonly SentencePieceTokenizer? tokenizer;
    private readonly bool typed;
    private readonly Func<IReadOnlyList<string>, float[][]>? standIn;
    // Runs share the session; disposing waits for the one under way (a manual scan nobody awaits may still run at shutdown).
    private readonly ReaderWriterLockSlim gate = new();
    private bool disposed;

    /// <summary>Loads <see cref="ModelFile"/> and <see cref="VocabularyFile"/> from <paramref name="folder"/>, if they are there.</summary>
    public Embeddings(string folder, ILogger<Embeddings> logger)
    {
        var model = Path.Combine(folder, ModelFile);
        var vocabulary = Path.Combine(folder, VocabularyFile);
        if (!File.Exists(model) || !File.Exists(vocabulary))
        {
            return;
        }
        try
        {
            using (var stream = File.OpenRead(vocabulary))
            {
                this.tokenizer = SentencePieceTokenizer.Create(stream, addBeginningOfSentence: false, addEndOfSentence: false);
            }
            // Half the cores: the organization's server does other work too. No memory arena: it would keep the largest batch's
            // memory for good (about 1.1 GB against 0.3 GB) for about a third more speed. No spinning: waiting threads would hold
            // the cores between batches, and requests starve.
            using var options = new Microsoft.ML.OnnxRuntime.SessionOptions { IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2), EnableCpuMemArena = false };
            options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
            options.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
            this.session = new InferenceSession(model, options);
            this.typed = this.session.InputMetadata.ContainsKey("token_type_ids");
        }
        catch (Exception e)
        {
            // A damaged or foreign file must not take search and the scan down with it: they go on by words.
            logger.LogError(e, "The model in {Folder} could not be loaded; search is by words only", folder);
            this.session = null;
        }
    }

    /// <summary>A stand-in for the model, for tests: it gets the texts without the e5 prefixes.</summary>
    internal Embeddings(Func<IReadOnlyList<string>, float[][]> standIn, double nearness)
    {
        this.standIn = standIn;
        this.Nearness = nearness;
    }

    /// <summary><see cref="Near"/>; a stand-in has its own, its texts are near in other ways.</summary>
    public double Nearness { get; } = Near;

    public bool Available => this.session is not null || this.standIn is not null;

    /// <summary>Vectors of passages of the norms, length 1.</summary>
    public float[][] Passages(IReadOnlyList<string> texts) =>
        this.standIn?.Invoke(texts) ?? this.Run(texts.Select(t => "passage: " + t).ToList());

    /// <summary>The vector of a search query, length 1.</summary>
    public float[] Query(string text) =>
        (this.standIn?.Invoke([text]) ?? this.Run(["query: " + text]))[0];

    /// <summary>The model's token ids of a text, &lt;s&gt; and &lt;/s&gt; included, at most 512.</summary>
    internal int[] Ids(string text)
    {
        var pieces = this.tokenizer!.EncodeToIds(text, false, false, MaxTokens - 2, out _, out _);
        return [Begin, .. pieces.Select(id => id == 0 ? Unknown : id + 1), End];
    }

    // One run for the batch: padded to its longest text, then the mean of the token vectors the mask keeps, made length 1.
    private float[][] Run(IReadOnlyList<string> texts)
    {
        if (this.session is null)
        {
            throw new InvalidOperationException("The model is not available.");
        }
        this.gate.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);
            return this.Run(this.session, texts);
        }
        finally
        {
            this.gate.ExitReadLock();
        }
    }

    private float[][] Run(InferenceSession session, IReadOnlyList<string> texts)
    {
        var ids = texts.Select(this.Ids).ToList();
        var length = ids.Max(i => i.Length);
        var tokens = new long[texts.Count * length];
        var mask = new long[tokens.Length];
        Array.Fill(tokens, Pad);
        for (var row = 0; row < ids.Count; row++)
        {
            for (var column = 0; column < ids[row].Length; column++)
            {
                tokens[row * length + column] = ids[row][column];
                mask[row * length + column] = 1;
            }
        }
        long[] shape = [texts.Count, length];
        using var tokenValue = OrtValue.CreateTensorValueFromMemory(tokens, shape);
        using var maskValue = OrtValue.CreateTensorValueFromMemory(mask, shape);
        using var typeValue = OrtValue.CreateTensorValueFromMemory(new long[tokens.Length], shape);
        var inputs = new Dictionary<string, OrtValue> { ["input_ids"] = tokenValue, ["attention_mask"] = maskValue };
        if (this.typed)
        {
            inputs["token_type_ids"] = typeValue;
        }
        using var run = new RunOptions();
        using var outputs = session.Run(run, inputs, ["last_hidden_state"]);
        var hidden = outputs[0].GetTensorDataAsSpan<float>();
        var vectors = new float[texts.Count][];
        for (var row = 0; row < texts.Count; row++)
        {
            var vector = new float[Dimensions];
            for (var column = 0; column < ids[row].Length; column++)
            {
                var token = hidden.Slice((row * length + column) * Dimensions, Dimensions);
                for (var i = 0; i < Dimensions; i++)
                {
                    vector[i] += token[i];
                }
            }
            // The mean and the length 1 differ by a factor only: dividing by the length alone gives the same vector.
            var norm = MathF.Sqrt(vector.Sum(v => v * v));
            for (var i = 0; i < Dimensions; i++)
            {
                vector[i] /= norm;
            }
            vectors[row] = vector;
        }
        return vectors;
    }

    public void Dispose()
    {
        this.gate.EnterWriteLock();
        try
        {
            this.disposed = true;
            this.session?.Dispose();
        }
        finally
        {
            this.gate.ExitWriteLock();
        }
    }
}

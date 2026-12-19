using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace RagChatbot.Embeddings;

/// <summary>Turns text into embedding vectors.</summary>
public interface IEmbedder
{
    float[] Embed(string text);
}

/// <summary>
/// all-MiniLM-L6-v2 sentence embeddings, computed locally with ONNX Runtime.
/// Same pipeline as sentence-transformers: BERT tokenizer (lowercase, max 256 tokens),
/// mean pooling over the attention mask, then L2 normalization. Output: 384 floats.
/// </summary>
public sealed class MiniLmEmbedder : IEmbedder, IDisposable
{
    private const string HuggingFaceBase = "https://huggingface.co/sentence-transformers/{0}/resolve/main/";
    private const int MaxSequenceLength = 256; // sentence-transformers' max_seq_length for this model

    private readonly InferenceSession _session;
    private readonly BertTokenizer _tokenizer;

    private MiniLmEmbedder(string modelPath, string vocabPath)
    {
        _session = new InferenceSession(modelPath);
        _tokenizer = BertTokenizer.Create(vocabPath);
    }

    /// <summary>Load the model from <paramref name="modelsDir"/>, downloading it on first use.</summary>
    public static MiniLmEmbedder Load(string modelsDir, string modelName = "all-MiniLM-L6-v2")
    {
        var dir = Path.Combine(modelsDir, modelName);
        Directory.CreateDirectory(dir);
        var modelPath = Path.Combine(dir, "model.onnx");
        var vocabPath = Path.Combine(dir, "vocab.txt");

        var baseUrl = string.Format(HuggingFaceBase, modelName);
        EnsureDownloaded(baseUrl + "onnx/model.onnx", modelPath);
        EnsureDownloaded(baseUrl + "vocab.txt", vocabPath);

        return new MiniLmEmbedder(modelPath, vocabPath);
    }

    private static void EnsureDownloaded(string url, string path)
    {
        if (File.Exists(path)) return;

        Console.WriteLine($"Downloading {url} ...");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        var tmp = path + ".part";
        using (var response = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
        {
            response.EnsureSuccessStatusCode();
            using var input = response.Content.ReadAsStream();
            using var output = File.Create(tmp);
            input.CopyTo(output);
        }
        File.Move(tmp, path, overwrite: true);
    }

    public float[] Embed(string text)
    {
        // [CLS] tokens... [SEP], truncated to the model's max sequence length
        var tokenIds = _tokenizer.EncodeToIds(text, addSpecialTokens: false);
        var bodyLength = Math.Min(tokenIds.Count, MaxSequenceLength - 2);
        var length = bodyLength + 2;

        var inputIds = new long[length];
        inputIds[0] = _tokenizer.ClassificationTokenId;
        for (var i = 0; i < bodyLength; i++) inputIds[i + 1] = tokenIds[i];
        inputIds[length - 1] = _tokenizer.SeparatorTokenId;

        var attentionMask = Enumerable.Repeat(1L, length).ToArray();
        var tokenTypeIds = new long[length];

        int[] shape = [1, length];
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(inputIds, shape)),
            NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(attentionMask, shape)),
            NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(tokenTypeIds, shape)),
        };

        using var results = _session.Run(inputs);
        var hidden = results.First(r => r.Name == "last_hidden_state").AsTensor<float>(); // [1, length, 384]
        var dim = hidden.Dimensions[2];

        // Mean pooling (every token is attended to, since there is no padding)
        var vector = new float[dim];
        for (var t = 0; t < length; t++)
            for (var d = 0; d < dim; d++)
                vector[d] += hidden[0, t, d];
        for (var d = 0; d < dim; d++) vector[d] /= length;

        // L2 normalization
        var norm = MathF.Sqrt(vector.Sum(v => v * v));
        if (norm > 0)
            for (var d = 0; d < dim; d++) vector[d] /= norm;

        return vector;
    }

    public void Dispose() => _session.Dispose();
}

using System.Text;
using Microsoft.ML.Tokenizers;

namespace Axon.Performance;

/// <summary>
/// Real BPE token counter backed by Microsoft.ML.Tokenizers (o200k_base and cl100k_base).
/// </summary>
public static class TokenCounter
{
    private static readonly Tokenizer O200k = TiktokenTokenizer.CreateForModel("gpt-4o");
    private static readonly Tokenizer Cl100k = TiktokenTokenizer.CreateForModel("gpt-4");

    public static int CountTokensO200k(string text) =>
        string.IsNullOrEmpty(text) ? 0 : O200k.CountTokens(text);

    public static int CountTokensCl100k(string text) =>
        string.IsNullOrEmpty(text) ? 0 : Cl100k.CountTokens(text);

    public static int CountBytes(string text) =>
        string.IsNullOrEmpty(text) ? 0 : Encoding.UTF8.GetByteCount(text);

    public static int CountChars(string text) => text.Length;

    public static int CountLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var lines = 1;
        foreach (var c in text)
        {
            if (c == '\n')
            {
                lines++;
            }
        }

        return lines;
    }

    public static TokenMetrics GetMetrics(string text) => new()
    {
        Bytes = CountBytes(text),
        Characters = CountChars(text),
        Lines = CountLines(text),
        TokensO200k = CountTokensO200k(text),
        TokensCl100k = CountTokensCl100k(text),
    };
}

/// <summary>
/// Real BPE token metrics for a serialized payload.
/// </summary>
public sealed record TokenMetrics
{
    public int Bytes { get; init; }

    public int Characters { get; init; }

    public int Lines { get; init; }

    public int TokensO200k { get; init; }

    public int TokensCl100k { get; init; }

    public double BytesPerTokenO200k => TokensO200k > 0 ? (double)Bytes / TokensO200k : 0;
}

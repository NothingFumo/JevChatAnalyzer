using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JevChatAnalyzer.Core.Judge.ChineseDecision;

/// <summary>
///     Chinese Decision 的 tokenizer.json（GPT-2 风格 ByteLevel BPE）纯 C# 实现。
///     不用 llama.cpp 自带分词：其换行 token 与 HF 不一致（\n 198 vs \r\n 317），会改变 logits。
/// </summary>
public sealed class ChineseDecisionTokenizer
{
    private const string SplitPattern =
        @"(?i:'s|'t|'re|'ve|'m|'ll|'d)|[^\r\n\p{L}\p{N}]?[\p{L}\p{M}]+|\p{N}| ?[^\s\p{L}\p{M}\p{N}]+[\r\n]*|\s*[\r\n]+|\s+(?!\S)|\s+";

    private readonly List<(string Text, int Id)> _added;
    private readonly Dictionary<(string, string), int> _ranks = [];
    private readonly Regex _split = new(SplitPattern, RegexOptions.Compiled);
    private readonly Dictionary<string, int> _vocab;
    private readonly Dictionary<byte, char> _byteToChar = [];

    public ChineseDecisionTokenizer(string tokenizerJsonPath)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(tokenizerJsonPath));
        var root = json.RootElement;

        _vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in root.GetProperty("model").GetProperty("vocab").EnumerateObject())
            _vocab[p.Name] = p.Value.GetInt32();

        var rank = 0;
        foreach (var merge in root.GetProperty("model").GetProperty("merges").EnumerateArray())
        {
            string[] parts;
            if (merge.ValueKind == JsonValueKind.Array)
                parts = merge.EnumerateArray().Select(e => e.GetString()!).ToArray();
            else
                parts = merge.GetString()!.Split(' ');
            if (parts.Length != 2) continue;
            _ranks[(parts[0], parts[1])] = rank++;
        }

        _added = root.GetProperty("added_tokens").EnumerateArray()
            .Select(t => (t.GetProperty("content").GetString()!, t.GetProperty("id").GetInt32()))
            .OrderByDescending(t => t.Item1.Length)
            .ToList();

        BuildByteMap();
    }

    public int[] Encode(string text)
    {
        var ids = new List<int>();
        var normalized = text.Normalize(NormalizationForm.FormC);
        var start = 0;
        while (start < normalized.Length)
        {
            var match = _added.FirstOrDefault(a =>
                string.CompareOrdinal(normalized, start, a.Text, 0, a.Text.Length) == 0);
            if (match.Text is not null)
            {
                ids.Add(match.Id);
                start += match.Text.Length;
                continue;
            }

            var next = _added
                .Select(a => normalized.IndexOf(a.Text, start, StringComparison.Ordinal))
                .Where(i => i >= 0)
                .DefaultIfEmpty(normalized.Length)
                .Min();
            var chunk = normalized[start..next];
            foreach (Match piece in _split.Matches(chunk))
                ids.AddRange(EncodePiece(piece.Value));
            start = next;
        }

        return [.. ids];
    }

    private IEnumerable<int> EncodePiece(string piece)
    {
        var symbols = Encoding.UTF8.GetBytes(piece).Select(b => _byteToChar[b].ToString()).ToList();
        if (symbols.Count == 0) yield break;

        while (symbols.Count > 1)
        {
            (int Index, int Rank) best = (-1, int.MaxValue);
            for (var i = 0; i + 1 < symbols.Count; i++)
                if (_ranks.TryGetValue((symbols[i], symbols[i + 1]), out var r) && r < best.Rank)
                    best = (i, r);

            if (best.Index < 0) break;

            var merged = symbols[best.Index] + symbols[best.Index + 1];
            symbols.RemoveAt(best.Index + 1);
            symbols[best.Index] = merged;
        }

        foreach (var symbol in symbols)
            yield return _vocab[symbol];
    }

    private void BuildByteMap()
    {
        var bs = new List<int>();
        for (var i = '!'; i <= '~'; i++) bs.Add(i);
        for (var i = '¡'; i <= '¬'; i++) bs.Add(i);
        for (var i = '®'; i <= 'ÿ'; i++) bs.Add(i);

        var cs = new List<int>(bs);
        var n = 0;
        for (var b = 0; b < 256; b++)
        {
            if (bs.Contains(b)) continue;
            bs.Add(b);
            cs.Add(256 + n++);
        }

        for (var i = 0; i < bs.Count; i++)
            _byteToChar[(byte)bs[i]] = (char)cs[i];
    }
}

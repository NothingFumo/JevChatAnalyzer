using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace JevChatAnalyzer.Core.Judge.Skejja;

/// <summary>
///     Skejja 本地推理：GLiClass 单编码器，ONNX Runtime + tokenizer.json。
///     提示格式与官方 skejja_infer.py 一致：'&lt;&lt;LABEL&gt;&gt;opt1…&lt;&lt;SEP&gt;&gt;text'。
/// </summary>
public sealed partial class SkejjaModel : IDisposable
{
    private static readonly Regex WantRegex = new(@"^Does the user want to (.*)\?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly Tokenizers.DotNet.Tokenizer _tokenizer;
    private readonly InferenceSession _session;
    private readonly double _temperature;
    private readonly double _temperatureScore;
    private readonly double _plattA;
    private readonly double _plattB;

    public SkejjaModel(string bundleDirectory, int threads = 4)
    {
        BundleDirectory = bundleDirectory;
        var modelPath = ResolveModelPath(bundleDirectory)
                        ?? throw new FileNotFoundException("Skejja 模型缺少 .onnx 文件", bundleDirectory);
        ModelFile = Path.GetFileName(modelPath);

        var options = new SessionOptions
        {
            IntraOpNumThreads = Math.Max(1, threads),
            InterOpNumThreads = 1,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };
        _session = new InferenceSession(modelPath, options);
        _tokenizer = new Tokenizers.DotNet.Tokenizer(Path.Combine(bundleDirectory, "tokenizer.json"));

        var calibration = LoadCalibration(bundleDirectory, ModelFile);
        _temperature = calibration.Temperature;
        _temperatureScore = calibration.TemperatureScore ?? calibration.Temperature;
        _plattA = calibration.PlattA;
        _plattB = calibration.PlattB;
    }

    public string BundleDirectory { get; }

    public string ModelFile { get; }

    public static string BuildPrompt(string text, IEnumerable<string> labels)
    {
        return string.Concat(labels.Select(l => $"<<LABEL>>{l}")) + "<<SEP>>" + text;
    }

    /// <summary>choice：K 个候选的校准概率。</summary>
    public double[] Choice(string text, IReadOnlyList<string> options)
    {
        if (options.Count == 0) throw new ArgumentException("choice 至少需要一个选项", nameof(options));
        var logits = Logits(text, options);
        return Softmax(logits, _temperature);
    }

    /// <summary>noul：P(true)。问题按官方约定写成 "Does the user want to X?"。</summary>
    public double Noul(string text, string question)
    {
        var match = WantRegex.Match(question.Trim());
        var label = match.Success ? match.Groups[1].Value : question.Trim();
        var logit = Logits(text, [label])[0];
        return Sigmoid(_plattA * logit + _plattB);
    }

    /// <summary>score：有序等级上的期望值与完整分布。</summary>
    public (double Value, double[] Probabilities) Score(string text, IReadOnlyList<string> levels,
        IReadOnlyList<double>? values = null)
    {
        if (levels.Count == 0) throw new ArgumentException("score 至少需要一个等级", nameof(levels));
        var scale = values ?? Enumerable.Range(0, levels.Count).Select(i => (double)i).ToArray();
        if (scale.Count != levels.Count)
            throw new ArgumentException("score 的分值数量必须与等级一致", nameof(values));

        var logits = Logits(text, levels);
        var probabilities = Softmax(logits, _temperatureScore);
        var expected = probabilities.Select((p, i) => p * scale[i]).Sum();
        return (expected, probabilities);
    }

    private double[] Logits(string text, IReadOnlyList<string> labels)
    {
        var prompt = BuildPrompt(text, labels);
        var encoded = _tokenizer.Encode(prompt).Select(v => (long)v).ToArray();
        var ids = new DenseTensor<long>(encoded, [1, encoded.Length]);
        var mask = new DenseTensor<long>(Enumerable.Repeat(1L, encoded.Length).ToArray(), [1, encoded.Length]);
        var slots = new DenseTensor<float>(new float[labels.Count], [labels.Count]);

        using var result = _session.Run(
        [
            NamedOnnxValue.CreateFromTensor("input_ids", ids),
            NamedOnnxValue.CreateFromTensor("attention_mask", mask),
            NamedOnnxValue.CreateFromTensor("label_slots", slots)
        ]);
        var logits = result.First(r => r.Name == "logits").AsTensor<float>();
        return Enumerable.Range(0, labels.Count).Select(i => (double)logits[0, i]).ToArray();
    }

    private static double[] Softmax(double[] logits, double temperature)
    {
        var scaled = logits.Select(v => v / temperature).ToArray();
        var max = scaled.Max();
        var exp = scaled.Select(v => Math.Exp(v - max)).ToArray();
        var sum = exp.Sum();
        return exp.Select(v => v / sum).ToArray();
    }

    private static double Sigmoid(double x)
    {
        return 1.0 / (1.0 + Math.Exp(-x));
    }

    private static string? ResolveModelPath(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        var files = Directory.GetFiles(dir, "*.onnx")
            .OrderBy(f => f.EndsWith(".int8dyn.onnx", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return files.FirstOrDefault();
    }

    private static Calibration LoadCalibration(string dir, string modelFile)
    {
        var path = Path.Combine(dir, "calibration.json");
        if (!File.Exists(path))
            throw new FileNotFoundException("Skejja 缺少 calibration.json", path);

        using var json = JsonDocument.Parse(File.ReadAllText(path));
        if (!json.RootElement.TryGetProperty(modelFile, out var entry))
            throw new InvalidDataException($"calibration.json 中没有 {modelFile} 的标定参数");

        var temp = entry.GetProperty("temperature").GetDouble();
        var score = entry.TryGetProperty("temperature_score", out var s) ? s.GetDouble() : (double?)null;
        var a = entry.TryGetProperty("platt_a", out var pa) ? pa.GetDouble() : 1.0;
        var b = entry.TryGetProperty("platt_b", out var pb) ? pb.GetDouble() : 0.0;
        return new Calibration(temp, score, a, b);
    }

    public void Dispose()
    {
        _session.Dispose();
    }

    private sealed record Calibration(double Temperature, double? TemperatureScore, double PlattA, double PlattB);
}

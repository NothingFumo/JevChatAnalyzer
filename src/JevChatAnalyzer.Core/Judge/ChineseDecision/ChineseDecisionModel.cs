using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Native;

namespace JevChatAnalyzer.Core.Judge.ChineseDecision;

/// <summary>
///     Chinese Decision GGUF 推理：Qwen3.5 + hmm-zh-v1 提示，读末位 A–Z logits 得到候选概率。
///     只在 CPU 上运行；一个实例持有一份权重，每次请求新建上下文避免 KV 残留。
/// </summary>
public sealed class ChineseDecisionModel : IDisposable
{
    private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string ChatPrefix = "<|im_start|>user\n";
    private const string ChatSuffix = "<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n";

    private static readonly JsonSerializerOptions StateJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _gate = new();
    private readonly ModelParams _parameters;
    private readonly LLamaWeights _weights;
    private readonly ChineseDecisionTokenizer _tokenizer;
    private LLamaContext? _context;
    private readonly double _temperature;

    private static int _nativeConfigured;
    private static bool _cudaEnabled;

    public ChineseDecisionModel(string modelDirectory, int threads = 8, bool useGpu = false)
    {
        var cuda = ConfigureNative(useGpu);
        ModelDirectory = modelDirectory;
        var gguf = Directory.GetFiles(modelDirectory, "*.gguf").FirstOrDefault()
                   ?? throw new FileNotFoundException("目录中没有 GGUF 权重", modelDirectory);
        ModelPath = gguf;
        _parameters = new ModelParams(gguf)
        {
            ContextSize = 4096,
            BatchSize = 1024,
            Threads = Math.Max(1, threads),
            GpuLayerCount = cuda ? -1 : 0
        };
        _weights = LoadWeights(cuda);
        // 官方 GGUF 路径用 tokenizer.json 而不是 llama.cpp 自带分词：换行等 token 不一致会改变 logits。
        _tokenizer = new ChineseDecisionTokenizer(Path.Combine(modelDirectory, "tokenizer.json"));
        _temperature = ReadTemperature(modelDirectory);
    }

    public string ModelDirectory { get; }

    public string ModelPath { get; }

    /// <summary>本次加载是否真的用上了 GPU（CUDA 不可用时回退 CPU）。</summary>
    public bool UsingGpu { get; private set; }

    /// <summary>choice：给定上下文、问题与候选，返回按候选顺序的概率。</summary>
    public double[] Choice(object state, string instructions,
        IReadOnlyList<(string Key, string Description)> options)
    {
        if (options.Count is 0 or > 26)
            throw new ArgumentException("choice 需要 1–26 个候选", nameof(options));

        var prompt = BuildPrompt(state, instructions, options);
        var probabilities = Predict(prompt, options.Count);
        return probabilities;
    }

    /// <summary>noul：P(true)。</summary>
    public double Noul(object state, string instructions,
        (string Key, string Description)? trueOption = null,
        (string Key, string Description)? falseOption = null)
    {
        var t = trueOption ?? ("true", "是");
        var f = falseOption ?? ("false", "否");
        var probabilities = Choice(state, instructions, [f, t]);
        return probabilities[1];
    }

    /// <summary>score：有序等级的概率分布与期望值。</summary>
    public (double Value, double[] Probabilities) Score(object state, string instructions,
        IReadOnlyList<string> levels, IReadOnlyList<double>? values = null)
    {
        var options = levels.Select((level, i) => ($"{i}", level)).ToList();
        var probabilities = Choice(state, instructions, options);
        var scale = values ?? Enumerable.Range(0, levels.Count).Select(i => (double)i).ToArray();
        if (scale.Count != levels.Count)
            throw new ArgumentException("分值数量必须与等级一致", nameof(values));
        return (probabilities.Select((p, i) => p * scale[i]).Sum(), probabilities);
    }

    public static string BuildPrompt(object state, string instructions,
        IReadOnlyList<(string Key, string Description)> options)
    {
        var json = state as string ?? JsonSerializer.Serialize(state, StateJson);
        var sb = new StringBuilder();
        sb.Append("待判断的上下文：\n").Append(json);
        sb.Append("\n\n问题：\n").Append(instructions);
        sb.Append("\n\n候选项：\n");
        for (var i = 0; i < options.Count; i++)
            sb.Append(Letters[i]).Append(": ").Append(options[i].Key).Append(" — ")
                .Append(options[i].Description).Append('\n');
        sb.Append("只返回候选项对应的字母。");
        return ChatPrefix + sb + ChatSuffix;
    }

    private double[] Predict(string prompt, int optionCount)
    {
        lock (_gate)
        {
            // 复用同一个 context：每题前清空 KV 与 Qwen3.5 的循环状态（等价官方 llm.reset()）。
            // 每题新建 context 会重复预留数百 MB 计算缓冲，七题判读会多花数秒。
            var context = _context ??= _weights.CreateContext(_parameters);
            context.NativeHandle.MemoryClear(true);
            var tokens = _tokenizer.Encode(prompt).Select(v => (LLamaToken)v).ToArray();
            if (tokens.Length >= _parameters.ContextSize)
                throw new InvalidOperationException("输入超过上下文长度（4096 tokens）");

            var batch = new LLamaBatch();
            for (var i = 0; i < tokens.Length; i++)
                batch.Add(tokens[i], i, (LLamaSeqId)0, i == tokens.Length - 1);
            var decode = context.Decode(batch);
            if (decode != DecodeResult.Ok)
                throw new InvalidOperationException($"llama_decode 失败：{decode}");

            var logits = context.NativeHandle.GetLogitsIth(-1);
            var scores = new double[optionCount];
            for (var i = 0; i < optionCount; i++)
            {
                var letter = Letters[i].ToString();
                var ids = _tokenizer.Encode(letter).ToArray();
                if (ids.Length != 1)
                    throw new InvalidOperationException($"候选字母 {letter} 不是单 token");
                scores[i] = logits[(int)ids[0]];
            }

            var scaled = scores.Select(v => v / _temperature).ToArray();
            var max = scaled.Max();
            var exp = scaled.Select(v => Math.Exp(v - max)).ToArray();
            var sum = exp.Sum();
            return exp.Select(v => v / sum).ToArray();
        }
    }

    /// <summary>首次加载前选择 CUDA 后端；同一进程只配置一次（切换开关需重启应用）。</summary>
    private static bool ConfigureNative(bool useGpu)
    {
        if (Interlocked.Exchange(ref _nativeConfigured, 1) == 0)
        {
            _cudaEnabled = useGpu && TryLocateCuda();
            NativeLibraryConfig.All.WithCuda(_cudaEnabled).WithAutoFallback(true);
        }

        return _cudaEnabled;
    }

    /// <summary>
    ///     LLamaSharp 通过 CUDA_PATH/version.json 判断 CUDA 版本；只接受完整 CUDA Toolkit。
    ///     找不到就只用 CPU，避免无谓的加载失败。
    /// </summary>
    private static bool TryLocateCuda()
    {
        // CPU 版没有打包 CUDA 原生库：直接判定不可用，避免无谓的加载尝试
        var cudaNative = Path.Combine(AppContext.BaseDirectory,
            "runtimes", "win-x64", "native", "cuda12", "llama.dll");
        if (!File.Exists(cudaNative)) return false;

        var configured = Environment.GetEnvironmentVariable("CUDA_PATH");
        if (!string.IsNullOrWhiteSpace(configured)
            && File.Exists(Path.Combine(configured, "version.json")))
            return true;

        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "NVIDIA GPU Computing Toolkit", "CUDA");
        if (!Directory.Exists(root)) return false;

        var version = Directory.GetDirectories(root)
            .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(p => File.Exists(Path.Combine(p, "version.json")));
        if (version is null) return false;
        Environment.SetEnvironmentVariable("CUDA_PATH", version);
        return true;
    }

    private LLamaWeights LoadWeights(bool useGpu)
    {
        if (!useGpu)
        {
            UsingGpu = false;
            return LLamaWeights.LoadFromFile(_parameters);
        }

        try
        {
            var weights = LLamaWeights.LoadFromFile(_parameters);
            UsingGpu = true;
            return weights;
        }
        catch
        {
            // 没有 CUDA 设备/运行库：回到 CPU 层，不阻断判读
            _parameters.GpuLayerCount = 0;
            UsingGpu = false;
            return LLamaWeights.LoadFromFile(_parameters);
        }
    }

    private static double ReadTemperature(string dir)
    {
        var path = Path.Combine(dir, "decision_config.json");
        if (!File.Exists(path)) return 1.0;
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        return json.RootElement.TryGetProperty("temperature", out var t) ? t.GetDouble() : 1.0;
    }

    public void Dispose()
    {
        _context?.Dispose();
        _weights.Dispose();
    }
}

namespace JevChatAnalyzer.Core.Judge;

/// <summary>判读模型的运行时类型（见 ADR-0013：TorchSharp / ONNX Runtime / llama.cpp）。</summary>
public enum JudgeRuntimeKind
{
    Onnx,
    LlamaCpp
}

/// <summary>模型下载源。Auto = 官方 HF 失败后回退 HF-Mirror。</summary>
public enum ModelMirror
{
    Auto,
    Official,
    HfMirror,
    ModelScope
}

/// <summary>模型包里的一个文件（相对模型目录）。</summary>
public sealed record JudgeModelFile(string RelativePath, long ApproxBytes);

/// <summary>Skejja 一类只发压缩包的模型：下载后由应用解包。</summary>
public sealed record JudgeModelArchive(string FileName, long ApproxBytes);

/// <summary>一个可下载的判读模型。</summary>
public sealed record JudgeModelSpec(
    string Id,
    string DisplayName,
    string Description,
    long ApproxBytes,
    JudgeRuntimeKind Runtime,
    IReadOnlyList<string> Tags,
    string Repository,
    string? ModelScopeRepository,
    IReadOnlyList<JudgeModelFile> Files,
    JudgeModelArchive? Archive = null)
{
}

/// <summary>七项本地判读模型的元数据。文件清单由对应适配器的票补齐。</summary>
public static class JudgeModelCatalog
{
    public const string LayaMultilingualId = "laya-multilingual";
    public const string LayaEnglishId = "laya-english";
    public const string LayaTypedId = "laya-typed-decisions";
    public const string SkejjaId = "skejja";
    public const string Decision08BId = "decision-0.8b";
    public const string Decision2BId = "decision-2b";
    public const string Decision4BId = "decision-4b";

    public const string DefaultId = LayaMultilingualId;

    public static IReadOnlyList<JudgeModelSpec> All { get; } =
    [
        new(LayaMultilingualId, "Laya multilingual",
            "mmBERT-base，100+ 语言，中文主力判读模型。",
            647L * 1024 * 1024, JudgeRuntimeKind.Onnx,
            ["中文", "多语言", "推荐"],
            "convaiinnovations/laya-multilingual", null,
            [
                new("config.json", 2083),
                new("encoder/config.json", 1938),
                new("model.safetensors", 643_835_514),
                new("rl_agent_config.json", 472),
                new("tokenizer/tokenizer.json", 34_363_188),
                new("tokenizer/tokenizer_config.json", 524)
            ]),
        new(LayaEnglishId, "Laya English",
            "ModernBERT-large，英文场景更强，不支持中文。",
            804L * 1024 * 1024, JudgeRuntimeKind.Onnx,
            ["英文"],
            "convaiinnovations/laya", null,
            [
                new("config.json", 2083),
                new("model.safetensors", 842_609_210),
                new("rl_agent_config.json", 745),
                new("tokenizer/tokenizer.json", 3_583_228),
                new("tokenizer/tokenizer_config.json", 308),
                new("encoder/config.json", 2083)
            ]),
        new(LayaTypedId, "Laya typed-decisions",
            "ModernBERT-large，面向客服/发票/安全事件等固定工作流。",
            807L * 1024 * 1024, JudgeRuntimeKind.Onnx,
            ["英文", "工作流"],
            "convaiinnovations/laya-typed-decisions", null,
            [
                new("config.json", 2084),
                new("model.safetensors", 842_609_220),
                new("rl_agent_config.json", 847),
                new("tokenizer/tokenizer.json", 3_583_228),
                new("tokenizer/tokenizer_config.json", 337),
                new("encoder/config.json", 2084)
            ]),
        new(SkejjaId, "Skejja",
            "57M 轻量编码器，CPU 快；仅英/意/西/德/法，不支持中文。",
            199L * 1024 * 1024, JudgeRuntimeKind.Onnx,
            ["英文", "轻量", "低配优先"],
            "vincyber/skejja-edge32k-ft6", null,
            [
                new("edge-v32k-ft6.int8.onnx", 550_000),
                new("edge-v32k-ft6.int8.onnx.data", 96L * 1024 * 1024),
                new("tokenizer.json", 1_800_000),
                new("calibration.json", 1000)
            ],
            new JudgeModelArchive("skejja-edge32k-ft6_onnx-int8.tar.gz", 199L * 1024 * 1024)),
        new(Decision08BId, "Chinese Decision 0.8B",
            "Qwen3.5-0.8B 决策模型，中文；CPU 最轻的一档。",
            812L * 1024 * 1024, JudgeRuntimeKind.LlamaCpp,
            ["中文", "轻量"],
            "quincyqiang/chinese-decision-0.8b-gguf", "quincyqiang/chinese-decision-0.8b-gguf",
            [
                new("chinese-decision-0.8b-Q8_0.gguf", 774L * 1024 * 1024),
                new("tokenizer.json", 19L * 1024 * 1024),
                new("chat_template.jinja", 2000),
                new("decision_config.json", 2000)
            ]),
        new(Decision2BId, "Chinese Decision 2B",
            "Qwen3.5-2B 决策模型，中文准确率更高；建议 16 GB 内存。",
            2010L * 1024 * 1024, JudgeRuntimeKind.LlamaCpp,
            ["中文", "均衡"],
            "quincyqiang/chinese-decision-2b-gguf", "quincyqiang/chinese-decision-2b-gguf",
            [
                new("chinese-decision-2b-Q8_0.gguf", 1919L * 1024 * 1024),
                new("tokenizer.json", 19L * 1024 * 1024),
                new("chat_template.jinja", 2000),
                new("decision_config.json", 2000)
            ]),
        new(Decision4BId, "Chinese Decision 4B",
            "Qwen3.5-4B 决策模型，中文最准；CPU 很慢，建议 16 GB 以上。",
            4480L * 1024 * 1024, JudgeRuntimeKind.LlamaCpp,
            ["中文", "高精度", "需大内存"],
            "quincyqiang/chinese-decision-4b-gguf", "quincyqiang/chinese-decision-4b-gguf",
            [
                new("chinese-decision-4b-Q8_0.gguf", 4275L * 1024 * 1024),
                new("tokenizer.json", 19L * 1024 * 1024),
                new("chat_template.jinja", 2000),
                new("decision_config.json", 2000)
            ])
    ];

    public static JudgeModelSpec Get(string id)
    {
        return All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal))
               ?? throw new ArgumentException($"未知判读模型：{id}", nameof(id));
    }
}

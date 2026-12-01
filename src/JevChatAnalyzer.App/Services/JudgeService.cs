using JevChatAnalyzer.Core.Draft;
using JevChatAnalyzer.Core.Judge;
using JevChatAnalyzer.Core.Judge.ChineseDecision;
using JevChatAnalyzer.Core.Judge.Laya;
using JevChatAnalyzer.Core.Judge.Skejja;
using JevChatAnalyzer.Core.Messages;
using JevChatAnalyzer.Core.Net;

namespace JevChatAnalyzer.App.Services;

/// <summary>本地判读的唯一入口：按设置选择模型，懒加载并支持热切换。</summary>
public sealed class JudgeService : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly JudgeRuntimeManager _manager = new();
    private readonly Func<AppSettings> _settings;

    public JudgeService(Func<AppSettings> settings)
    {
        _settings = settings;
    }

    public JudgeModelInstaller Installer { get; } = new();

    public string SelectedModelId => _settings().JudgeModelId;

    public IJudgeRuntime? Current => _manager.Current;

    /// <summary>已接入运行时的模型（其余目录项待 ONNX/Skejja 适配器）。</summary>
    public static IReadOnlyList<JudgeModelSpec> SupportedModels { get; } = JudgeModelCatalog.All
        .Where(s => s.Id is JudgeModelCatalog.LayaMultilingualId or JudgeModelCatalog.LayaEnglishId
            or JudgeModelCatalog.LayaTypedId or JudgeModelCatalog.SkejjaId or JudgeModelCatalog.Decision08BId
            or JudgeModelCatalog.Decision2BId or JudgeModelCatalog.Decision4BId)
        .ToList();

    public async Task<JudgeVerdict> JudgeAsync(JudgeRequest request, CancellationToken ct = default)
    {
        var runtime = await GetRuntimeAsync(ct).ConfigureAwait(false);
        return await runtime.JudgeAsync(request, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DraftSuggestion>> RerankAsync(JudgeRequest request,
        IReadOnlyList<DraftSuggestion> candidates, CancellationToken ct = default)
    {
        var runtime = await GetRuntimeAsync(ct).ConfigureAwait(false);
        return await runtime.RerankAsync(request, candidates, ct).ConfigureAwait(false);
    }

    /// <summary>热切换到指定模型：加载成功才写回设置；失败时设置与旧模型都保持不变。</summary>
    public async Task SwitchToAsync(string modelId, CancellationToken ct = default)
    {
        var spec = JudgeModelCatalog.Get(modelId);
        if (!SupportedModels.Contains(spec))
            throw new JudgeException($"「{spec.DisplayName}」的本地运行时尚未接入。");

        var previous = _settings().JudgeModelId;
        _settings().JudgeModelId = modelId;
        try
        {
            // 模型加载是同步的重活（GGUF 数秒），放到线程池，避免卡 UI
            await Task.Run(() => GetRuntimeAsync(ct), ct).ConfigureAwait(false);
        }
        catch
        {
            _settings().JudgeModelId = previous;
            throw;
        }
    }

    /// <summary>启动预热：只加载已就绪的当前模型，失败不抛出（首次判读会重试并给出具体错误）。</summary>
    public async Task WarmupAsync(CancellationToken ct = default)
    {
        try
        {
            var spec = JudgeModelCatalog.Get(SelectedModelId);
            if (!SupportedModels.Contains(spec)) return;
            var (present, total, _) = Status(spec.Id);
            if (total == 0 || present < total) return;
            await Task.Run(() => GetRuntimeAsync(ct), ct).ConfigureAwait(false);
        }
        catch
        {
            // 预热失败不影响启动
        }
    }

    /// <summary>下载（或补齐）指定模型。</summary>
    public async Task DownloadAsync(string modelId, IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var spec = JudgeModelCatalog.Get(modelId);
        if (spec.Id == JudgeModelCatalog.LayaMultilingualId)
        {
            await new LayaModel().EnsureAsync(progress, ct).ConfigureAwait(false);
            return;
        }

        if (spec.Id is JudgeModelCatalog.LayaEnglishId or JudgeModelCatalog.LayaTypedId)
        {
            await Installer.DownloadAsync(spec, Mirror(), progress, ct).ConfigureAwait(false);
            return;
        }

        if (spec.Runtime != JudgeRuntimeKind.LlamaCpp)
            throw new JudgeException($"「{spec.DisplayName}」的下载源尚未接入。");

        await Installer.DownloadAsync(spec, Mirror(), progress, ct).ConfigureAwait(false);
    }

    /// <summary>模型就绪状态（实查文件）。</summary>
    public (int Present, int Total, string Directory) Status(string modelId)
    {
        var spec = JudgeModelCatalog.Get(modelId);
        if (spec.Id == JudgeModelCatalog.LayaMultilingualId)
        {
            // 导出好的 ONNX 优先；否则回退旧的 Torch 权重目录
            var onnx = LayaOnnxStatus(spec, Installer);
            if (onnx.Present == onnx.Total) return onnx;
            var dir = LayaModel.DefaultDirectory();
            var status = new LayaModel(dir).Status();
            return (status.Present, status.Total, dir);
        }

        if (spec.Id is JudgeModelCatalog.LayaEnglishId or JudgeModelCatalog.LayaTypedId)
        {
            // 有 ONNX 用 ONNX；否则原始权重也可直接由 TorchSharp 运行，不要求用户导出。
            var onnx = LayaOnnxStatus(spec, Installer);
            if (onnx.Present == onnx.Total) return onnx;
            var (weights, files) = Installer.Status(spec);
            return (weights, files, Installer.DirectoryOf(spec));
        }

        var (present, total) = Installer.Status(spec);
        return (present, total, Installer.DirectoryOf(spec));
    }

    public ValueTask DisposeAsync()
    {
        return _manager.DisposeAsync();
    }

    private async Task<IJudgeRuntime> GetRuntimeAsync(CancellationToken ct)
    {
        var id = _settings().JudgeModelId;
        if (_manager.Current is { } current && string.Equals(current.ModelId, id, StringComparison.Ordinal))
            return current;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_manager.Current is { } again && string.Equals(again.ModelId, id, StringComparison.Ordinal))
                return again;

            var spec = JudgeModelCatalog.Get(id);
            var factory = CreateFactory(spec);
            var ok = await _manager.SwitchAsync(id, factory, ct).ConfigureAwait(false);
            if (!ok) throw new JudgeException($"加载「{spec.DisplayName}」失败。");
            return _manager.Current!;
        }
        finally
        {
            _gate.Release();
        }
    }

    private Func<IJudgeRuntime> CreateFactory(JudgeModelSpec spec)
    {
        if (spec.Id == JudgeModelCatalog.LayaMultilingualId)
        {
            var onnx = LayaOnnxStatus(spec, Installer);
            if (onnx.Present == onnx.Total)
                return () => new LayaJudge(new LayaModel(onnx.Directory), useOnnx: true, modelId: spec.Id);

            var status = new LayaModel().Status();
            if (!status.Ready)
                throw new JudgeException(
                    $"「{spec.DisplayName}」未下载完整（{status.Present}/{status.Total} 文件），请先在设置中下载。");
            return () => new LayaJudge();
        }

        if (spec.Id is JudgeModelCatalog.LayaEnglishId or JudgeModelCatalog.LayaTypedId)
        {
            var layaDir = Installer.DirectoryOf(spec);
            var onnx = LayaOnnxStatus(spec, Installer);
            if (onnx.Present == onnx.Total)
                return () => new LayaJudge(new LayaModel(layaDir), useOnnx: true, modelId: spec.Id);
            if (!Installer.IsReady(spec))
            {
                var (present, total) = Installer.Status(spec);
                throw new JudgeException(
                    $"「{spec.DisplayName}」未下载完整（{present}/{total} 文件），请先在设置中下载。");
            }

            // 应用内直接加载原始权重（TorchSharp），用户无需 Python 或预导出 ONNX。
            return () => new LayaJudge(new LayaModel(layaDir), useOnnx: false, modelId: spec.Id);
        }

        if (spec.Id == JudgeModelCatalog.SkejjaId)
        {
            if (!Installer.IsReady(spec))
            {
                var (present, total) = Installer.Status(spec);
                throw new JudgeException(
                    $"「{spec.DisplayName}」未下载完整（{present}/{total} 文件），请先在设置中下载。");
            }

            var skejjaThreads = Math.Clamp(_settings().JudgeThreads, 1, 32);
            var skejjaDir = Installer.DirectoryOf(spec);
            return () => new SkejjaRuntime(spec.Id, skejjaDir, skejjaThreads);
        }

        if (spec.Runtime != JudgeRuntimeKind.LlamaCpp)
            throw new JudgeException($"「{spec.DisplayName}」的本地运行时尚未接入。");

        if (!Installer.IsReady(spec))
        {
            var (present, total) = Installer.Status(spec);
            throw new JudgeException(
                $"「{spec.DisplayName}」未下载完整（{present}/{total} 文件），请先在设置中下载。");
        }

        var dir = Installer.DirectoryOf(spec);
        var threads = Math.Clamp(_settings().JudgeThreads, 1, 32);
        return () => new ChineseDecisionRuntime(spec.Id, dir, threads);
    }

    /// <summary>单个模型的磁盘占用（multilingual 含旧 Torch 权重目录）。</summary>
    public long SizeOf(string modelId)
    {
        var spec = JudgeModelCatalog.Get(modelId);
        var size = JudgeModelInstaller.DirectorySize(Installer.DirectoryOf(spec));
        if (spec.Id == JudgeModelCatalog.LayaMultilingualId)
            size += JudgeModelInstaller.DirectorySize(LayaModel.DefaultDirectory());
        return size;
    }

    public long TotalSize()
    {
        return JudgeModelCatalog.All.Sum(s => SizeOf(s.Id));
    }

    /// <summary>删除模型文件；若正在使用先释放运行时，并把设置回退到默认模型。</summary>
    public async Task DeleteAsync(string modelId, CancellationToken ct = default)
    {
        var spec = JudgeModelCatalog.Get(modelId);
        if (string.Equals(_manager.Current?.ModelId, modelId, StringComparison.Ordinal))
            await _manager.UnloadAsync().ConfigureAwait(false);

        Installer.Delete(spec);
        if (spec.Id == JudgeModelCatalog.LayaMultilingualId)
        {
            var torchDir = LayaModel.DefaultDirectory();
            if (Directory.Exists(torchDir)) Directory.Delete(torchDir, true);
        }

        if (string.Equals(_settings().JudgeModelId, modelId, StringComparison.Ordinal))
            _settings().JudgeModelId = JudgeModelCatalog.DefaultId;
        ct.ThrowIfCancellationRequested();
    }

    private static readonly string[] LayaOnnxFiles =
        ["encoder.onnx", "head.onnx", "tokenizer.json", "rl_agent_config.json"];

    private static (int Present, int Total, string Directory) LayaOnnxStatus(
        JudgeModelSpec spec, JudgeModelInstaller installer)
    {
        var dir = installer.DirectoryOf(spec);
        var present = LayaOnnxFiles.Count(f => File.Exists(Path.Combine(dir, f)));
        return (present, LayaOnnxFiles.Length, dir);
    }

    private ModelMirror Mirror()
    {
        return _settings().ModelMirror.ToLowerInvariant() switch
        {
            "official" => ModelMirror.Official,
            "hf-mirror" => ModelMirror.HfMirror,
            "modelscope" => ModelMirror.ModelScope,
            _ => ModelMirror.Auto
        };
    }
}

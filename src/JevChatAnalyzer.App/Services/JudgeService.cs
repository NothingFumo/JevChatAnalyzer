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

    private readonly JudgeModelStore _store = new();

    public string SelectedModelId => _settings().JudgeModelId;

    public IJudgeRuntime? Current => _manager.Current;

    public async Task<JudgeVerdict> JudgeAsync(JudgeRequest request, CancellationToken ct = default)
    {
        await GetRuntimeAsync(ct).ConfigureAwait(false);
        return await _manager.JudgeAsync(request, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DraftSuggestion>> RerankAsync(JudgeRequest request,
        IReadOnlyList<DraftSuggestion> candidates, CancellationToken ct = default)
    {
        await GetRuntimeAsync(ct).ConfigureAwait(false);
        return await _manager.RerankAsync(request, candidates, ct).ConfigureAwait(false);
    }

    /// <summary>热切换到指定模型：加载成功才写回设置；失败时设置与旧模型都保持不变。</summary>
    public async Task SwitchToAsync(string modelId, CancellationToken ct = default)
    {
        JudgeModelCatalog.Get(modelId);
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
    public Task DownloadAsync(string modelId, IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var spec = JudgeModelCatalog.Get(modelId);
        return _store.DownloadAsync(spec, Mirror(), progress, ct);
    }

    /// <summary>模型就绪状态（实查文件）。</summary>
    public (int Present, int Total, string Directory) Status(string modelId)
    {
        var spec = JudgeModelCatalog.Get(modelId);
        var (present, total) = _store.Status(spec);
        return (present, total, _store.DirectoryOf(spec));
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
        if (!_store.IsReady(spec))
        {
            var (present, total) = _store.Status(spec);
            throw new JudgeException(
                $"「{spec.DisplayName}」未下载完整（{present}/{total} 文件），请先在设置中下载。");
        }

        var dir = _store.DirectoryOf(spec);
        var threads = Math.Clamp(_settings().JudgeThreads, 1, 32);

        if (spec.Id is JudgeModelCatalog.LayaMultilingualId or JudgeModelCatalog.LayaEnglishId
            or JudgeModelCatalog.LayaTypedId)
            return () => new LayaJudge(new LayaModel(dir), spec.Id);

        if (spec.Id == JudgeModelCatalog.SkejjaId)
            return () => new SkejjaRuntime(spec.Id, dir, threads);

        if (spec.Runtime == JudgeRuntimeKind.LlamaCpp)
            return () => new ChineseDecisionRuntime(spec.Id, dir, threads);

        throw new JudgeException($"「{spec.DisplayName}」的本地运行时尚未接入。");
    }

    /// <summary>单个模型的磁盘占用（multilingual 含旧 Torch 权重目录）。</summary>
    public long SizeOf(string modelId)
    {
        var spec = JudgeModelCatalog.Get(modelId);
        return _store.SizeOf(spec);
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

        _store.Delete(spec);

        if (string.Equals(_settings().JudgeModelId, modelId, StringComparison.Ordinal))
            _settings().JudgeModelId = JudgeModelCatalog.DefaultId;
        ct.ThrowIfCancellationRequested();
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

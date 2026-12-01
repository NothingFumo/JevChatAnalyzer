using JevChatAnalyzer.Core.Draft;
using JevChatAnalyzer.Core.Judge.ChineseDecision;
using JevChatAnalyzer.Core.Judge.Laya;
using JevChatAnalyzer.Core.Judge.Skejja;
using JevChatAnalyzer.Core.Messages;
using JevChatAnalyzer.Core.Net;

namespace JevChatAnalyzer.Core.Judge;

/// <summary>判读设置中引擎需要的三项（AppSettings 直接实现）。</summary>
public interface IJudgeSettings
{
    string JudgeModelId { get; set; }

    int JudgeThreads { get; }

    string ModelMirror { get; }

    bool JudgeUseGpu { get; }
}

/// <summary>
///     本地判读的唯一深模块：设置驱动的懒加载、热切换、在飞排空、下载/占用/删除。
///     调用方只依赖这个 interface；模型目录与运行时工厂都在实现内部。
/// </summary>
public sealed class JudgeEngine : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private readonly IJudgeSettings _settings;
    private readonly JudgeModelStore _store;
    private readonly Func<JudgeModelSpec, IJudgeRuntime> _factory;

    private IJudgeRuntime? _current;
    private int _inFlight;
    private bool _draining;
    private TaskCompletionSource _idle = NewSignal();
    private TaskCompletionSource _resume = NewSignal();

    public JudgeEngine(IJudgeSettings settings, JudgeModelStore? store = null,
        Func<JudgeModelSpec, IJudgeRuntime>? runtimeFactory = null)
    {
        _settings = settings;
        _store = store ?? new JudgeModelStore();
        _factory = runtimeFactory ?? CreateRuntime;
    }

    public JudgeModelStore Store => _store;

    public string SelectedModelId => _settings.JudgeModelId;

    public IJudgeRuntime? Current
    {
        get
        {
            lock (_sync) return _current;
        }
    }

    public async Task<JudgeVerdict> JudgeAsync(JudgeRequest request, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(false, ct).ConfigureAwait(false);
        var runtime = await RentAsync(ct).ConfigureAwait(false);
        try
        {
            return await runtime.JudgeAsync(request, ct).ConfigureAwait(false);
        }
        finally
        {
            Return();
        }
    }

    public async Task<IReadOnlyList<DraftSuggestion>> RerankAsync(JudgeRequest request,
        IReadOnlyList<DraftSuggestion> candidates, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(false, ct).ConfigureAwait(false);
        var runtime = await RentAsync(ct).ConfigureAwait(false);
        try
        {
            return await runtime.RerankAsync(request, candidates, ct).ConfigureAwait(false);
        }
        finally
        {
            Return();
        }
    }

    /// <summary>热切换：加载成功才写回设置；失败时设置与旧模型都保持不变。</summary>
    public async Task SwitchToAsync(string modelId, CancellationToken ct = default)
    {
        var spec = JudgeModelCatalog.Get(modelId);
        var previous = _settings.JudgeModelId;
        _settings.JudgeModelId = spec.Id;
        try
        {
            await EnsureLoadedAsync(true, ct).ConfigureAwait(false);
        }
        catch
        {
            _settings.JudgeModelId = previous;
            throw;
        }
    }

    /// <summary>启动预热：只加载已就绪的当前模型，失败不抛出。</summary>
    public async Task WarmupAsync(CancellationToken ct = default)
    {
        try
        {
            var spec = JudgeModelCatalog.Get(SelectedModelId);
            var (present, total, _) = Status(spec.Id);
            if (total == 0 || present < total) return;
            await EnsureLoadedAsync(false, ct).ConfigureAwait(false);
        }
        catch
        {
            // 预热失败不影响启动
        }
    }

    public Task DownloadAsync(string modelId, IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var spec = JudgeModelCatalog.Get(modelId);
        return _store.DownloadAsync(spec, Mirror(), progress, ct);
    }

    public (int Present, int Total, string Directory) Status(string modelId)
    {
        var spec = JudgeModelCatalog.Get(modelId);
        var (present, total) = _store.Status(spec);
        return (present, total, _store.DirectoryOf(spec));
    }

    public long SizeOf(string modelId)
    {
        return _store.SizeOf(JudgeModelCatalog.Get(modelId));
    }

    public long TotalSize()
    {
        return JudgeModelCatalog.All.Sum(s => _store.SizeOf(s));
    }

    /// <summary>删除模型文件；若正在使用先排空并卸载，并把设置回退到默认模型。</summary>
    public async Task DeleteAsync(string modelId, CancellationToken ct = default)
    {
        var spec = JudgeModelCatalog.Get(modelId);
        if (string.Equals(Current?.ModelId, modelId, StringComparison.Ordinal))
            await UnloadAsync().ConfigureAwait(false);

        _store.Delete(spec);
        if (string.Equals(_settings.JudgeModelId, modelId, StringComparison.Ordinal))
            _settings.JudgeModelId = JudgeModelCatalog.DefaultId;
        ct.ThrowIfCancellationRequested();
    }

    public async ValueTask DisposeAsync()
    {
        await UnloadAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    /// <summary>排空在飞判读后卸载当前模型。</summary>
    private async Task UnloadAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await DrainAsync().ConfigureAwait(false);
            try
            {
                IJudgeRuntime? current;
                lock (_sync)
                {
                    current = _current;
                    _current = null;
                }

                if (current is not null)
                {
                    await current.UnloadAsync().ConfigureAwait(false);
                    await current.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                EndDrain();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureLoadedAsync(bool force, CancellationToken ct)
    {
        var id = _settings.JudgeModelId;
        if (!force && IsCurrent(id)) return;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!force && IsCurrent(id)) return;

            var spec = JudgeModelCatalog.Get(id);
            var next = _factory(spec);
            await DrainAsync().ConfigureAwait(false);
            try
            {
                IJudgeRuntime? previous;
                lock (_sync)
                {
                    previous = _current;
                    _current = next;
                }

                if (previous is not null)
                {
                    await previous.UnloadAsync().ConfigureAwait(false);
                    await previous.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                EndDrain();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool IsCurrent(string id)
    {
        lock (_sync)
            return _current is { } current
                   && string.Equals(current.ModelId, id, StringComparison.Ordinal);
    }

    private async Task<IJudgeRuntime> RentAsync(CancellationToken ct)
    {
        while (true)
        {
            Task? wait = null;
            lock (_sync)
            {
                if (!_draining)
                {
                    var runtime = _current
                                  ?? throw new JudgeException("判读模型尚未加载。");
                    _inFlight++;
                    return runtime;
                }

                wait = _resume.Task;
            }

            await wait.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private void Return()
    {
        lock (_sync)
        {
            _inFlight--;
            if (_inFlight > 0) return;
            _idle.TrySetResult();
            _idle = NewSignal();
        }
    }

    private async Task DrainAsync()
    {
        Task? wait = null;
        lock (_sync)
        {
            _draining = true;
            if (_inFlight > 0) wait = _idle.Task;
        }

        if (wait is not null) await wait.ConfigureAwait(false);
    }

    private void EndDrain()
    {
        lock (_sync)
        {
            _draining = false;
            _resume.TrySetResult();
            _resume = NewSignal();
        }
    }

    private IJudgeRuntime CreateRuntime(JudgeModelSpec spec)
    {
        if (!_store.IsReady(spec))
        {
            var (present, total) = _store.Status(spec);
            throw new JudgeException(
                $"「{spec.DisplayName}」未下载完整（{present}/{total} 文件），请先在设置中下载。");
        }

        var dir = _store.DirectoryOf(spec);
        var threads = Math.Clamp(_settings.JudgeThreads, 1, 32);

        if (spec.Id is JudgeModelCatalog.LayaMultilingualId or JudgeModelCatalog.LayaEnglishId
            or JudgeModelCatalog.LayaTypedId)
            return new LayaJudge(new LayaModel(dir), spec.Id);

        if (spec.Id == JudgeModelCatalog.SkejjaId)
            return new SevenQuestionJudge(new SkejjaAnswerer(spec.Id, dir, threads), "skejja");

        if (spec.Runtime == JudgeRuntimeKind.LlamaCpp)
            return new SevenQuestionJudge(
                new ChineseDecisionAnswerer(spec.Id, dir, threads, _settings.JudgeUseGpu),
                "chinese-decision");

        throw new JudgeException($"「{spec.DisplayName}」的本地运行时尚未接入。");
    }

    private ModelMirror Mirror()
    {
        return _settings.ModelMirror.ToLowerInvariant() switch
        {
            "official" => ModelMirror.Official,
            "hf-mirror" => ModelMirror.HfMirror,
            "modelscope" => ModelMirror.ModelScope,
            _ => ModelMirror.Auto
        };
    }

    private static TaskCompletionSource NewSignal()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

using JevChatAnalyzer.Core.Messages;
using JevChatAnalyzer.Core.Draft;

namespace JevChatAnalyzer.Core.Judge;

/// <summary>判读运行时：加载一个模型包并回答判读请求。热切换的最小契约。</summary>
public interface IJudgeRuntime : IAsyncDisposable
{
    string ModelId { get; }

    Task<JudgeVerdict> JudgeAsync(JudgeRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<DraftSuggestion>> RerankAsync(JudgeRequest request,
        IReadOnlyList<DraftSuggestion> candidates, CancellationToken ct = default);

    /// <summary>
    ///     卸载模型资源（保留对象）。切换/删除前由管理器调用，等待在飞判读结束后再释放。
    ///     调用后不应再进入新的判读；重复调用应幂等。
    /// </summary>
    Task UnloadAsync();
}

/// <summary>
///     单活动模型的运行时管理：先加载新模型，成功后再释放旧模型；加载失败时旧模型继续可用。
///     切换/卸载会先排空在飞判读，避免推理中途释放模型；排空期间新判读等待切换完成。
/// </summary>
public sealed class JudgeRuntimeManager : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();

    private IJudgeRuntime? _current;
    private int _inFlight;
    private bool _draining;
    private TaskCompletionSource _idle = NewSignal();
    private TaskCompletionSource _resume = NewSignal();

    public IJudgeRuntime? Current
    {
        get
        {
            lock (_sync) return _current;
        }
    }

    /// <summary>排空在飞判读后执行一次判读。</summary>
    public async Task<JudgeVerdict> JudgeAsync(JudgeRequest request, CancellationToken ct = default)
    {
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

    /// <summary>切到指定模型；返回 false 表示新模型加载失败，旧模型保持不变。</summary>
    public async Task<bool> SwitchAsync(string modelId, Func<IJudgeRuntime> factory,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_sync)
                if (string.Equals(_current?.ModelId, modelId, StringComparison.Ordinal))
                    return true;

            IJudgeRuntime next;
            try
            {
                next = factory();
            }
            catch
            {
                return false;
            }

            await DrainAsync().ConfigureAwait(false);
            IJudgeRuntime? previous;
            try
            {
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

            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>排空在飞判读后卸载当前模型（不改变设置）；用于删除文件前解除占用。</summary>
    public async Task UnloadAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await DrainAsync().ConfigureAwait(false);
            IJudgeRuntime? current;
            try
            {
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

    public async ValueTask DisposeAsync()
    {
        await UnloadAsync().ConfigureAwait(false);
        _gate.Dispose();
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
                                  ?? throw new InvalidOperationException("没有已加载的判读模型。");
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

    private static TaskCompletionSource NewSignal()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

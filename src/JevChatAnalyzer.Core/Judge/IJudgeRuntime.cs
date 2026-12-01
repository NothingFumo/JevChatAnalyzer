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
}

/// <summary>
///     单活动模型的运行时管理：先加载新模型，成功后再释放旧模型；加载失败时旧模型继续可用。
///     同一时刻只允许一个切换在飞。
/// </summary>
public sealed class JudgeRuntimeManager : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IJudgeRuntime? _current;

    public IJudgeRuntime? Current => _current;

    /// <summary>切到指定模型；返回 false 表示新模型加载失败，旧模型保持不变。</summary>
    public async Task<bool> SwitchAsync(string modelId, Func<IJudgeRuntime> factory,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (string.Equals(_current?.ModelId, modelId, StringComparison.Ordinal)) return true;

            IJudgeRuntime next;
            try
            {
                next = factory();
            }
            catch
            {
                return false;
            }

            var previous = _current;
            _current = next;
            if (previous is not null) await previous.DisposeAsync().ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>释放当前模型（不改变设置）；用于删除文件前解除占用。</summary>
    public async Task UnloadAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var current = _current;
            _current = null;
            if (current is not null) await current.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var current = _current;
            _current = null;
            if (current is not null) await current.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }
}

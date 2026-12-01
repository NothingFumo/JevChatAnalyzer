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

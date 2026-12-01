using System.Text.Json;
using System.Text.Json.Nodes;
using JevChatAnalyzer.Core.Draft;
using JevChatAnalyzer.Core.Messages;

namespace JevChatAnalyzer.Core.Judge;

/// <summary>
///     判读后端的 seam：只负责“一道题怎么答”和“候选怎么重排”。
///     七题循环、风险合并、结论组装由 SevenQuestionJudge 持有。
/// </summary>
public abstract class JudgeAnswerer : IAsyncDisposable
{
    public abstract string ModelId { get; }

    public abstract Task<JudgeAnswer> AnswerAsync(JsonObject state, QuestionSpec spec, CancellationToken ct);

    /// <summary>默认逐题；批量预测后端可覆盖以保留一次前向。</summary>
    public virtual async Task<IReadOnlyDictionary<string, JudgeAnswer>> AnswerAllAsync(
        JsonObject state, IReadOnlyList<QuestionSpec> specs, CancellationToken ct)
    {
        var answers = new Dictionary<string, JudgeAnswer>();
        foreach (var spec in specs)
        {
            ct.ThrowIfCancellationRequested();
            answers[spec.Id] = await AnswerAsync(state, spec, ct).ConfigureAwait(false);
        }

        return answers;
    }

    public abstract Task<IReadOnlyList<DraftSuggestion>> RerankAsync(JsonObject state,
        IReadOnlyList<DraftSuggestion> candidates, CancellationToken ct);

    public abstract Task UnloadAsync();

    public virtual ValueTask DisposeAsync()
    {
        return new ValueTask(UnloadAsync());
    }
}

/// <summary>
///     七题判读口径的唯一实现：state → 逐题答案 → 风险合并 → 结论/摘要；候选重排也在这里。
///     各判读后端只提供 JudgeAnswerer。
/// </summary>
public class SevenQuestionJudge : IJudgeRuntime
{
    private readonly JudgeAnswerer _answerer;
    private readonly string _backend;

    public SevenQuestionJudge(JudgeAnswerer answerer, string backend)
    {
        _answerer = answerer;
        _backend = backend;
    }

    public string ModelId => _answerer.ModelId;

    public async Task<JudgeVerdict> JudgeAsync(JudgeRequest request, CancellationToken ct = default)
    {
        var state = JudgeProtocol.BuildState(request);
        var answers = new Dictionary<string, JudgeAnswer>(
            await _answerer.AnswerAllAsync(state, JudgeProtocol.Specs, ct).ConfigureAwait(false));
        answers[JudgeProtocol.RiskId] = MergeRisk(request, answers.GetValueOrDefault(JudgeProtocol.RiskId));
        return JudgeProtocol.ToVerdict(answers, ModelId, _backend);
    }

    public async Task<IReadOnlyList<DraftSuggestion>> RerankAsync(JudgeRequest request,
        IReadOnlyList<DraftSuggestion> candidates, CancellationToken ct = default)
    {
        if (candidates.Count < 2) return candidates;
        var state = JudgeProtocol.BuildState(request);
        state["候选回复"] = JsonNode.Parse(JsonSerializer.Serialize(
            candidates.Select((c, i) => new { id = $"候选{i + 1}", text = c.Text })));
        return await _answerer.RerankAsync(state, candidates, ct).ConfigureAwait(false);
    }

    public Task UnloadAsync()
    {
        return _answerer.UnloadAsync();
    }

    public ValueTask DisposeAsync()
    {
        return _answerer.DisposeAsync();
    }

    /// <summary>模型风险与确定性规则取更高风险，避免“无风险”的假安心。</summary>
    private static JudgeAnswer MergeRisk(JudgeRequest request, JudgeAnswer? model)
    {
        var rule = RiskScanner.Scan(request.Focus.Text);
        var probability = model is null ? rule.Value : Math.Max(rule.Value, Math.Clamp(model.Value, 0, 1));
        var probabilities = new Dictionary<string, double>
        {
            ["true"] = probability,
            ["false"] = 1 - probability
        };
        return new JudgeAnswer("noul", probability >= 0.5 ? "是" : "否", probability,
            Math.Max(probability, 1 - probability), probabilities);
    }
}

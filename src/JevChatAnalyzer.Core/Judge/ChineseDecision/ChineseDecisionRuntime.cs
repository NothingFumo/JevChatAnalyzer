using System.Text.Json;
using System.Text.Json.Nodes;
using JevChatAnalyzer.Core.Draft;
using JevChatAnalyzer.Core.Judge.Laya;
using JevChatAnalyzer.Core.Messages;

namespace JevChatAnalyzer.Core.Judge.ChineseDecision;

/// <summary>
///     Chinese Decision 的判读运行时：每题一次前向，读候选项字母的概率。
///     风险题叠加确定性关键词兜底（模型与规则取更高风险），避免给出“无风险”的假安心。
/// </summary>
public sealed class ChineseDecisionRuntime : IJudgeRuntime
{
    private ChineseDecisionModel? _model;

    public ChineseDecisionRuntime(string modelId, string modelDirectory, int threads = 8)
    {
        ModelId = modelId;
        _model = new ChineseDecisionModel(modelDirectory, threads);
    }

    public string ModelId { get; }

    public Task<JudgeVerdict> JudgeAsync(JudgeRequest request, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var model = _model ?? throw new JudgeException("模型已卸载。");
            var state = JudgeProtocol.BuildState(request);
            var answers = new Dictionary<string, JudgeAnswer>();
            foreach (var spec in JudgeProtocol.Specs)
            {
                ct.ThrowIfCancellationRequested();
                answers[spec.Id] = Answer(model, spec, state, request);
            }

            return JudgeProtocol.ToVerdict(answers, ModelId, "chinese-decision");
        }, ct);
    }

    public Task<IReadOnlyList<DraftSuggestion>> RerankAsync(JudgeRequest request,
        IReadOnlyList<DraftSuggestion> candidates, CancellationToken ct = default)
    {
        if (candidates.Count < 2) return Task.FromResult(candidates);
        return Task.Run(() =>
        {
            var model = _model ?? throw new JudgeException("模型已卸载。");
            var state = JudgeProtocol.BuildState(request);
            state["候选回复"] = JsonNode.Parse(JsonSerializer.Serialize(
                candidates.Select((c, i) => new { id = $"候选{i + 1}", text = c.Text })));
            var spec = JudgeProtocol.RerankSpec(candidates.Select(c => c.Text).ToArray());
            var options = spec.Options!.Select(o => (o.Label, o.Description)).ToList();
            ct.ThrowIfCancellationRequested();
            var probabilities = model.Choice(state, spec.Instructions, options);
            var index = probabilities.Select((p, i) => (p, i)).MaxBy(x => x.p).i;
            var ordered = new List<DraftSuggestion> { candidates[index] };
            ordered.AddRange(candidates.Where((_, i) => i != index));
            return (IReadOnlyList<DraftSuggestion>)ordered;
        }, ct);
    }

    public Task UnloadAsync()
    {
        var model = Interlocked.Exchange(ref _model, null);
        model?.Dispose();
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        return new ValueTask(UnloadAsync());
    }

    private JudgeAnswer Answer(ChineseDecisionModel model, QuestionSpec spec, JsonObject state,
        JudgeRequest request)
    {
        switch (spec.Kind)
        {
            case "score":
            {
                var (value, probabilities) = model.Score(state, spec.Instructions, spec.Levels!);
                return new JudgeAnswer("score", null, value, probabilities.Max());
            }
            case "noul":
            {
                var trueText = spec.Noul?.True ?? "是";
                var falseText = spec.Noul?.False ?? "否";
                var probability = model.Noul(state, spec.Instructions,
                    ("true", trueText), ("false", falseText));
                return NoulAnswer(spec, request, probability);
            }
            default:
            {
                var options = spec.Options!.Select(o => (o.Label, o.Description)).ToList();
                var probabilities = model.Choice(state, spec.Instructions, options);
                var index = probabilities.Select((p, i) => (p, i)).MaxBy(x => x.p).i;
                var byLabel = options.Select((o, i) => (o.Label, probabilities[i]))
                    .ToDictionary(x => x.Label, x => x.Item2);
                return new JudgeAnswer("choice", options[index].Label, 0, probabilities[index], byLabel);
            }
        }
    }

    private static JudgeAnswer NoulAnswer(QuestionSpec spec, JudgeRequest request, double probability)
    {
        if (spec.Id == JudgeProtocol.RiskId)
        {
            var rule = RiskScanner.Scan(request.Focus.Text);
            // 规则命中高风险/需留意时，取两者更高值；模型的概率仍保留在分布里
            if (rule.Value > probability) probability = rule.Value;
        }

        var probabilities = new Dictionary<string, double>
        {
            ["true"] = probability,
            ["false"] = 1 - probability
        };
        return new JudgeAnswer("noul", probability >= 0.5 ? "是" : "否", probability,
            Math.Max(probability, 1 - probability), probabilities);
    }
}

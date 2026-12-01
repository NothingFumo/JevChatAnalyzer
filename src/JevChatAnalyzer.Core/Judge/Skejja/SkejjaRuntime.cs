using JevChatAnalyzer.Core.Draft;
using JevChatAnalyzer.Core.Judge.Laya;
using JevChatAnalyzer.Core.Messages;

namespace JevChatAnalyzer.Core.Judge.Skejja;

/// <summary>
///     Skejja 判读运行时：GLiClass 单编码器，适合英/意/西/德/法；中文能力缺失，
///     风险题沿用确定性关键词兜底，其余题的选项描述直接作为标签。
/// </summary>
public sealed class SkejjaRuntime : IJudgeRuntime
{
    private SkejjaModel? _model;

    public SkejjaRuntime(string modelId, string bundleDirectory, int threads = 4)
    {
        ModelId = modelId;
        _model = new SkejjaModel(bundleDirectory, threads);
    }

    public string ModelId { get; }

    public Task<JudgeVerdict> JudgeAsync(JudgeRequest request, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var model = _model ?? throw new JudgeException("模型已卸载。");
            var state = JudgeProtocol.BuildState(request).ToJsonString();
            var answers = new Dictionary<string, JudgeAnswer>();
            foreach (var spec in JudgeProtocol.Specs)
            {
                ct.ThrowIfCancellationRequested();
                answers[spec.Id] = spec.Kind switch
                {
                    "score" => Score(model, spec, state),
                    "noul" => Noul(spec, request),
                    _ => Choice(model, spec, state)
                };
            }

            return JudgeProtocol.ToVerdict(answers, ModelId, "skejja");
        }, ct);
    }

    public Task<IReadOnlyList<DraftSuggestion>> RerankAsync(JudgeRequest request,
        IReadOnlyList<DraftSuggestion> candidates, CancellationToken ct = default)
    {
        if (candidates.Count < 2) return Task.FromResult(candidates);
        return Task.Run(() =>
        {
            var model = _model ?? throw new JudgeException("模型已卸载。");
            var state = JudgeProtocol.BuildState(request).ToJsonString();
            var spec = JudgeProtocol.RerankSpec(candidates.Select(c => c.Text).ToArray());
            var labels = candidates.Select(c => c.Text).ToList();
            ct.ThrowIfCancellationRequested();
            var probabilities = model.Choice(state + "\n" + spec.Instructions, labels);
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

    private static JudgeAnswer Choice(SkejjaModel model, QuestionSpec spec, string state)
    {
        var options = spec.Options!;
        var labels = options.Select(o => o.Description).ToList();
        var probabilities = model.Choice(state + "\n" + spec.Instructions, labels);
        var index = probabilities.Select((p, i) => (p, i)).MaxBy(x => x.p).i;
        var byLabel = options.Select((o, i) => (o.Label, probabilities[i]))
            .ToDictionary(x => x.Label, x => x.Item2);
        return new JudgeAnswer("choice", options[index].Label, 0, probabilities[index], byLabel);
    }

    private static JudgeAnswer Score(SkejjaModel model, QuestionSpec spec, string state)
    {
        var (value, probabilities) = model.Score(state + "\n" + spec.Instructions, spec.Levels!);
        return new JudgeAnswer("score", null, value, probabilities.Max());
    }

    private static JudgeAnswer Noul(QuestionSpec spec, JudgeRequest request)
    {
        // Skejja 不支持中文；风险题用确定性关键词规则，避免模型随机给出“无风险”。
        var rule = RiskScanner.Scan(request.Focus.Text);
        var probability = rule.Value;
        var probabilities = new Dictionary<string, double>
        {
            ["true"] = probability,
            ["false"] = 1 - probability
        };
        return new JudgeAnswer("noul", probability >= 0.5 ? "是" : "否", probability,
            Math.Max(probability, 1 - probability), probabilities);
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;
using JevChatAnalyzer.Core.Draft;
using JevChatAnalyzer.Core.Judge.Laya;
using JevChatAnalyzer.Core.Messages;

namespace JevChatAnalyzer.Core.Judge.ChineseDecision;

/// <summary>Chinese Decision 后端：每题一次前向，读候选项字母的概率。</summary>
public sealed class ChineseDecisionAnswerer : JudgeAnswerer
{
    private readonly string _modelId;
    private ChineseDecisionModel? _model;

    public ChineseDecisionAnswerer(string modelId, string modelDirectory, int threads = 8,
        bool useGpu = false)
    {
        _modelId = modelId;
        _model = new ChineseDecisionModel(modelDirectory, threads, useGpu);
    }

    public override string ModelId => _modelId;

    public override Task<JudgeAnswer> AnswerAsync(JsonObject state, QuestionSpec spec,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var model = _model ?? throw new JudgeException("模型已卸载。");
            return spec.Kind switch
            {
                "score" => Score(model, state, spec),
                "noul" => Noul(model, state, spec),
                _ => Choice(model, state, spec)
            };
        }, ct);
    }

    public override Task<IReadOnlyList<DraftSuggestion>> RerankAsync(JsonObject state,
        IReadOnlyList<DraftSuggestion> candidates, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var model = _model ?? throw new JudgeException("模型已卸载。");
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

    public override Task UnloadAsync()
    {
        var model = Interlocked.Exchange(ref _model, null);
        model?.Dispose();
        return Task.CompletedTask;
    }

    private static JudgeAnswer Choice(ChineseDecisionModel model, JsonObject state, QuestionSpec spec)
    {
        var options = spec.Options!.Select(o => (o.Label, o.Description)).ToList();
        var probabilities = model.Choice(state, spec.Instructions, options);
        var index = probabilities.Select((p, i) => (p, i)).MaxBy(x => x.p).i;
        var byLabel = options.Select((o, i) => (o.Label, probabilities[i]))
            .ToDictionary(x => x.Label, x => x.Item2);
        return new JudgeAnswer("choice", options[index].Label, 0, probabilities[index], byLabel);
    }

    private static JudgeAnswer Score(ChineseDecisionModel model, JsonObject state, QuestionSpec spec)
    {
        var (value, probabilities) = model.Score(state, spec.Instructions, spec.Levels!);
        return new JudgeAnswer("score", null, value, probabilities.Max());
    }

    private static JudgeAnswer Noul(ChineseDecisionModel model, JsonObject state, QuestionSpec spec)
    {
        var trueText = spec.Noul?.True ?? "是";
        var falseText = spec.Noul?.False ?? "否";
        var probability = model.Noul(state, spec.Instructions, ("true", trueText), ("false", falseText));
        var probabilities = new Dictionary<string, double>
        {
            ["true"] = probability,
            ["false"] = 1 - probability
        };
        return new JudgeAnswer("noul", probability >= 0.5 ? "是" : "否", probability,
            Math.Max(probability, 1 - probability), probabilities);
    }
}

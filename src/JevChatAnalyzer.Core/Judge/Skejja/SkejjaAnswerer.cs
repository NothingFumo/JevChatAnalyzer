using System.Text.Json.Nodes;
using JevChatAnalyzer.Core.Draft;
using JevChatAnalyzer.Core.Judge.Laya;
using JevChatAnalyzer.Core.Messages;

namespace JevChatAnalyzer.Core.Judge.Skejja;

/// <summary>Skejja 后端：GLiClass 单编码器，选项描述直接作为标签。</summary>
public sealed class SkejjaAnswerer : JudgeAnswerer
{
    private readonly string _modelId;
    private SkejjaModel? _model;

    public SkejjaAnswerer(string modelId, string bundleDirectory, int threads = 4)
    {
        _modelId = modelId;
        _model = new SkejjaModel(bundleDirectory, threads);
    }

    public override string ModelId => _modelId;

    public override Task<JudgeAnswer> AnswerAsync(JsonObject state, QuestionSpec spec,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var model = _model ?? throw new JudgeException("模型已卸载。");
            var text = state.ToJsonString();
            return spec.Kind switch
            {
                "score" => Score(model, text, spec),
                "noul" => Noul(model, text, spec),
                _ => Choice(model, text, spec)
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
            var text = state.ToJsonString() + "\n" + spec.Instructions;
            var probabilities = model.Choice(text, candidates.Select(c => c.Text).ToList());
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

    private static JudgeAnswer Choice(SkejjaModel model, string text, QuestionSpec spec)
    {
        var options = spec.Options!;
        var labels = options.Select(o => o.Description).ToList();
        var probabilities = model.Choice(text + "\n" + spec.Instructions, labels);
        var index = probabilities.Select((p, i) => (p, i)).MaxBy(x => x.p).i;
        var byLabel = options.Select((o, i) => (o.Label, probabilities[i]))
            .ToDictionary(x => x.Label, x => x.Item2);
        return new JudgeAnswer("choice", options[index].Label, 0, probabilities[index], byLabel);
    }

    private static JudgeAnswer Score(SkejjaModel model, string text, QuestionSpec spec)
    {
        var (value, probabilities) = model.Score(text + "\n" + spec.Instructions, spec.Levels!);
        return new JudgeAnswer("score", null, value, probabilities.Max());
    }

    private static JudgeAnswer Noul(SkejjaModel model, string text, QuestionSpec spec)
    {
        var probability = model.Noul(text, spec.Instructions);
        var probabilities = new Dictionary<string, double>
        {
            ["true"] = probability,
            ["false"] = 1 - probability
        };
        return new JudgeAnswer("noul", probability >= 0.5 ? "是" : "否", probability,
            Math.Max(probability, 1 - probability), probabilities);
    }
}

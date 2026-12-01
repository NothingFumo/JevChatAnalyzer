using System.Text.Json.Nodes;
using JevChatAnalyzer.Core.Draft;
using JevChatAnalyzer.Core.Messages;

namespace JevChatAnalyzer.Core.Judge.Laya;

/// <summary>
///     Laya 判读后端：把 NLaya 的 state+questions 适配成 JudgeAnswerer，七题口径由 SevenQuestionJudge 持有。
/// </summary>
public sealed class LayaJudge : SevenQuestionJudge
{
    private readonly IAnswerSource _source;

    public LayaJudge() : this(new LayaModel())
    {
    }

    public LayaJudge(LayaModel model) : this(model, (string?)null)
    {
    }

    public LayaJudge(LayaModel model, string? modelId)
        : this(model, new LayaAnswerSource(model), modelId)
    {
    }

    internal LayaJudge(LayaModel model, IAnswerSource source, string? modelId = null)
        : base(new LayaAnswerer(model, source, modelId ?? source.ModelId), "laya")
    {
        Model = model;
        _source = source;
    }

    /// <summary>模型（下载与就绪状态）。</summary>
    public LayaModel Model { get; }

    public LayaModelStatus Status()
    {
        return Model.Status();
    }

    /// <summary>预加载引擎（应用启动时后台调用）：模型未就绪或加载失败都直接返回，首次判读会重试。</summary>
    public async Task WarmupAsync(CancellationToken ct = default)
    {
        if (!Model.Status().Ready) return;
        try
        {
            await _source.WarmupAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // 预热失败不影响启动；首次判读会重新加载并给出具体错误
        }
    }
}

internal sealed class LayaAnswerer : JudgeAnswerer
{
    private readonly LayaModel _model;
    private readonly IAnswerSource _source;
    private readonly string _modelId;

    public LayaAnswerer(LayaModel model, IAnswerSource source, string modelId)
    {
        _model = model;
        _source = source;
        _modelId = modelId;
    }

    public override string ModelId => _modelId;

    public override async Task<IReadOnlyDictionary<string, JudgeAnswer>> AnswerAllAsync(
        JsonObject state, IReadOnlyList<QuestionSpec> specs, CancellationToken ct)
    {
        EnsureReady();
        try
        {
            return await _source.AnswerAsync(state, specs, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new JudgeException($"laya 判读失败：{e.Message}", e);
        }
    }

    public override async Task<JudgeAnswer> AnswerAsync(JsonObject state, QuestionSpec spec,
        CancellationToken ct)
    {
        var answers = await AnswerAllAsync(state, [spec], ct).ConfigureAwait(false);
        return answers.TryGetValue(spec.Id, out var answer)
            ? answer
            : throw new JudgeException("laya 没有返回该题的答案。");
    }

    public override async Task<IReadOnlyList<DraftSuggestion>> RerankAsync(JsonObject state,
        IReadOnlyList<DraftSuggestion> candidates, CancellationToken ct)
    {
        EnsureReady();
        var spec = JudgeProtocol.RerankSpec(candidates.Select(c => c.Text).ToArray());
        try
        {
            var answers = await _source.AnswerAsync(state, [spec], ct).ConfigureAwait(false);
            var index = answers.TryGetValue(spec.Id, out var answer)
                ? JudgeProtocol.PickCandidate(answer.Label, candidates.Count)
                : -1;
            if (index < 0) return candidates;
            var ordered = new List<DraftSuggestion> { candidates[index] };
            ordered.AddRange(candidates.Where((_, i) => i != index));
            return ordered;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new JudgeException($"候选重排序失败：{e.Message}", e);
        }
    }

    public override Task UnloadAsync()
    {
        return _source.UnloadAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        await _source.DisposeAsync().ConfigureAwait(false);
    }

    private void EnsureReady()
    {
        var status = _model.Status();
        if (status.Ready) return;
        throw new JudgeException(
            $"laya 模型未就绪（{status.Present}/{status.Total} 文件）：请到 设置 → 本地判读模型 下载模型。\n" +
            $"目录：{status.Directory}");
    }
}

/// <summary>判读失败（模型未就绪或引擎异常）。</summary>
public sealed class JudgeException : Exception
{
    public JudgeException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

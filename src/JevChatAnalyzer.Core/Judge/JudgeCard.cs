namespace JevChatAnalyzer.Core.Judge;

/// <summary>设置页判读模型卡片的五态。</summary>
public enum JudgeCardStatus
{
    NotDownloaded,
    Downloading,
    Ready,
    Active,
    Failed
}

/// <summary>卡片状态机输出：文案由 UI 映射，行为由这三个布尔决定。</summary>
public readonly record struct JudgeCardView(
    JudgeCardStatus Status,
    bool CanActivate,
    bool CanDownload,
    bool CanDelete,
    string? Error);

/// <summary>把模型状态与操作状态收敛成卡片五态，页面不再自己判断。</summary>
public static class JudgeCard
{
    public static JudgeCardView Describe(int present, int total, bool active, bool busy, string? error,
        long size)
    {
        var ready = total > 0 && present == total;
        var canDelete = size > 0 && !busy;

        if (!string.IsNullOrEmpty(error))
            return new JudgeCardView(JudgeCardStatus.Failed, ready, !ready, canDelete, error);
        if (busy)
            return new JudgeCardView(JudgeCardStatus.Downloading, false, false, false, null);
        if (active)
            return new JudgeCardView(JudgeCardStatus.Active, false, false, canDelete, null);
        if (ready)
            return new JudgeCardView(JudgeCardStatus.Ready, true, false, canDelete, null);
        return new JudgeCardView(JudgeCardStatus.NotDownloaded, false, true, canDelete, null);
    }
}

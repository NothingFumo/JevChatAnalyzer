namespace JevChatAnalyzer.Core.Judge.Laya;

/// <summary>模型就绪状态（设置页显示、判读前置检查共用）。</summary>
public sealed record LayaModelStatus(string Directory, int Present, int Total)
{
    public bool Ready => Present == Total;

    public int Missing => Total - Present;
}

/// <summary>
///     laya-multilingual checkpoint 的目录与就绪判定。
///     文件下载由 JudgeModelStore 统一负责；这里只回答“目录里的 6 个文件是否齐”。
/// </summary>
public sealed class LayaModel
{
    /// <summary>checkpoint 相对路径清单（与 JudgeModelCatalog 的 laya-multilingual 条目同源）。</summary>
    public static readonly string[] Files = JudgeModelCatalog
        .Get(JudgeModelCatalog.LayaMultilingualId).Files
        .Select(f => f.RelativePath)
        .ToArray();

    public LayaModel(string? directory = null)
    {
        Directory = string.IsNullOrWhiteSpace(directory) ? DefaultDirectory() : directory;
    }

    /// <summary>checkpoint 目录。</summary>
    public string Directory { get; }

    /// <summary>默认目录：文档\JevChatAnalyzer\models\judge\laya-multilingual。</summary>
    public static string DefaultDirectory()
    {
        return Path.Combine(JudgeModelStore.DefaultRoot, JudgeModelCatalog.LayaMultilingualId);
    }

    /// <summary>当前就绪状态（实查文件，不缓存）。</summary>
    public LayaModelStatus Status()
    {
        var present = Files.Count(f =>
        {
            var path = Path.Combine(Directory, f.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(path) && new FileInfo(path).Length > 0;
        });
        return new LayaModelStatus(Directory, present, Files.Length);
    }
}

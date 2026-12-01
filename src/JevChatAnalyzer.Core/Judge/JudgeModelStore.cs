using System.Formats.Tar;
using System.IO.Compression;
using JevChatAnalyzer.Core.Net;

namespace JevChatAnalyzer.Core.Judge;

/// <summary>
///     判读模型的本地安装：目录、就绪判定、镜像源选择、逐文件下载与压缩包解包。
///     只负责文件，不加载运行时。
/// </summary>
public sealed class JudgeModelStore
{
    public static string DefaultRoot => Path.Combine(ModelDirs.DocumentsRoot(), "judge");

    public JudgeModelStore(string? root = null)
    {
        Root = root ?? DefaultRoot;
        if (string.Equals(Root, DefaultRoot, StringComparison.OrdinalIgnoreCase))
            MigrateLegacyLaya();
    }

    public string Root { get; }

    /// <summary>把旧版 Laya multilingual 目录搬到统一模型目录（仅默认根执行一次，幂等）。</summary>
    private void MigrateLegacyLaya()
    {
        var files = JudgeModelCatalog.Get(JudgeModelCatalog.LayaMultilingualId).Files
            .Select(f => f.RelativePath).ToArray();
        var target = Path.Combine(Root, JudgeModelCatalog.LayaMultilingualId);
        ModelDirs.Migrate(target, ModelDirs.LayaMultilingual(), files);
        var legacyLocal = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "JevChatAnalyzer", "models", "laya-multilingual");
        ModelDirs.Migrate(target, legacyLocal, files);
    }

    public string DirectoryOf(JudgeModelSpec spec)
    {
        return Path.Combine(Root, spec.Id);
    }

    public (int Present, int Total) Status(JudgeModelSpec spec)
    {
        var dir = DirectoryOf(spec);
        var present = spec.Files.Count(f => IsReady(Path.Combine(dir, Normalize(f.RelativePath))));
        return (present, spec.Files.Count);
    }

    /// <summary>模型目录占用（字节；不存在为 0）。</summary>
    public long SizeOf(JudgeModelSpec spec)
    {
        return DirectorySize(DirectoryOf(spec));
    }

    public static long DirectorySize(string dir)
    {
        if (!Directory.Exists(dir)) return 0;
        try
        {
            return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Sum(f => new FileInfo(f).Length);
        }
        catch (IOException)
        {
            return 0;
        }
    }

    /// <summary>删除模型目录（调用方应先释放运行时）。</summary>
    public void Delete(JudgeModelSpec spec)
    {
        var dir = DirectoryOf(spec);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    public bool IsReady(JudgeModelSpec spec)
    {
        var (present, total) = Status(spec);
        return total > 0 && present == total;
    }

    /// <summary>下载（或补齐）一个模型。已存在的文件跳过；失败自动换下一个源。</summary>
    public async Task DownloadAsync(JudgeModelSpec spec, ModelMirror mirror,
        IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        if (spec.Files.Count == 0 && spec.Archive is null)
            throw new InvalidOperationException($"「{spec.DisplayName}」没有可下载的文件清单。");

        var dir = DirectoryOf(spec);
        Directory.CreateDirectory(dir);

        if (spec.Archive is { } archive)
        {
            var archivePath = Path.Combine(dir, archive.FileName);
            if (!IsReady(archivePath))
                await DownloadWithFallbackAsync(spec, archive.FileName, mirror, archivePath, progress, ct)
                    .ConfigureAwait(false);
            ExtractArchive(archivePath, dir);
            TryDelete(archivePath);
            FlattenSingleDirectory(dir);
            return;
        }

        foreach (var file in spec.Files)
        {
            ct.ThrowIfCancellationRequested();
            var dest = Path.Combine(dir, Normalize(file.RelativePath));
            if (IsReady(dest)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            await DownloadWithFallbackAsync(spec, file.RelativePath, mirror, dest, progress, ct)
                .ConfigureAwait(false);
        }
    }

    private static async Task DownloadWithFallbackAsync(JudgeModelSpec spec, string relativePath,
        ModelMirror mirror, string dest, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var errors = new List<string>();
        foreach (var (url, host) in Resolve(spec, relativePath, mirror))
        {
            try
            {
                await HttpDownload.DownloadAsync(url, dest, ct, progress,
                    host.Contains("modelscope", StringComparison.OrdinalIgnoreCase)
                        ? "https://modelscope.cn/"
                        : null).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                errors.Add($"{host}: {e.Message}");
            }
        }

        throw new InvalidOperationException(
            $"下载 {relativePath} 失败（{string.Join("、", errors.Select(e => e.Split(':')[0]))}）：\n" +
            string.Join("\n", errors));
    }

    /// <summary>按镜像设置给出候选 URL（顺序即尝试顺序）。</summary>
    public static IReadOnlyList<(string Url, string Host)> Resolve(JudgeModelSpec spec,
        string relativePath, ModelMirror mirror)
    {
        var file = relativePath.Replace('\\', '/').TrimStart('/');
        var official = ($"https://huggingface.co/{spec.Repository}/resolve/main/{file}", "huggingface.co");
        var hfMirror = ($"https://hf-mirror.com/{spec.Repository}/resolve/main/{file}", "hf-mirror.com");
        var modelScope = spec.ModelScopeRepository is { } repo
            ? ($"https://modelscope.cn/models/{repo}/resolve/master/{file}", "modelscope.cn")
            : ((string, string)?)null;

        return mirror switch
        {
            ModelMirror.Official => [official],
            ModelMirror.HfMirror => [hfMirror],
            ModelMirror.ModelScope => modelScope is { } ms ? [ms] : [official, hfMirror],
            _ => [official, hfMirror]
        };
    }

    /// <summary>tar.gz 常带一个顶层目录（如 skejja-edge32k-ft6_onnx-int8/）；解包后展平，运行时不猜路径。</summary>
    internal static void FlattenSingleDirectory(string dir)
    {
        var dirs = Directory.GetDirectories(dir);
        if (dirs.Length != 1 || Directory.GetFiles(dir).Length != 0) return;
        var inner = dirs[0];
        foreach (var file in Directory.GetFiles(inner))
            File.Move(file, Path.Combine(dir, Path.GetFileName(file)));
        foreach (var sub in Directory.GetDirectories(inner))
            Directory.Move(sub, Path.Combine(dir, Path.GetFileName(sub)));
        Directory.Delete(inner);
    }

    private static void ExtractArchive(string archivePath, string dir)
    {
        using var file = File.OpenRead(archivePath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        TarFile.ExtractToDirectory(gzip, dir, overwriteFiles: true);

        // 压缩包通常带一个顶层目录：把它的内容拍平到模型目录，避免多一层路径。
        var entries = Directory.GetFileSystemEntries(dir)
            .Where(e => !string.Equals(e, archivePath, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (entries.Count != 1 || !Directory.Exists(entries[0])) return;

        var top = entries[0];
        foreach (var child in Directory.GetFileSystemEntries(top))
            Directory.Move(child, Path.Combine(dir, Path.GetFileName(child)));
        Directory.Delete(top, recursive: true);
    }

    private static string Normalize(string relative)
    {
        return relative.Replace('/', Path.DirectorySeparatorChar);
    }

    private static bool IsReady(string path)
    {
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
        }
    }
}

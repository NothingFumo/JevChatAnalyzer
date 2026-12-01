using System.Diagnostics;

namespace JevChatAnalyzer.Core.Judge.Laya;

/// <summary>
///     本地把 Laya 原始权重导出为 ONNX（encoder.onnx + head.onnx）。
///     依赖用户的 Python 环境（torch + laya + onnx + onnxruntime）；只负责调用脚本与收尾。
/// </summary>
public sealed class LayaOnnxExporter
{
    public static readonly string[] RequiredOnnxFiles = ["encoder.onnx", "head.onnx"];

    /// <summary>脚本位置：应用输出目录 scripts/（优先），开发时回退到仓库 scripts/。</summary>
    public static string? FindScript()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "scripts", "export_laya_onnx.py"),
            Path.Combine(Environment.CurrentDirectory, "scripts", "export_laya_onnx.py")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    public async Task ExportAsync(string modelDir, string outDir, IProgress<string>? log = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(Path.Combine(modelDir, "model.safetensors")))
            throw new JudgeException($"原始权重不完整：{modelDir} 缺少 model.safetensors");

        var script = FindScript()
                     ?? throw new JudgeException("找不到 scripts/export_laya_onnx.py，请重新安装应用。");
        var python = await ResolvePythonAsync(ct).ConfigureAwait(false);

        Directory.CreateDirectory(outDir);
        // 脚本用 shutil.move 写入 --out-dir；Windows 上目标已存在会失败，所以先导出到临时目录再覆盖。
        var tempDir = Path.Combine(outDir, ".onnx-export");
        if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);

        var psi = new ProcessStartInfo(python)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add(script);
        psi.ArgumentList.Add("--model-dir");
        psi.ArgumentList.Add(modelDir);
        psi.ArgumentList.Add("--out-dir");
        psi.ArgumentList.Add(tempDir);

        using var process = Process.Start(psi)
                            ?? throw new JudgeException("无法启动 Python 进程。");
        var tail = new Queue<string>();
        void OnLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (tail)
            {
                tail.Enqueue(line);
                while (tail.Count > 20) tail.Dequeue();
            }

            log?.Report(line.Trim());
        }

        process.OutputDataReceived += (_, e) => OnLine(e.Data);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var registration = ct.Register(() =>
        {
            try
            {
                process.Kill(true);
            }
            catch
            {
                /* 已退出 */
            }
        });

        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(true);
                }
                catch
                {
                }
            }
        }

        if (process.ExitCode != 0)
        {
            string detail;
            lock (tail) detail = string.Join("\n", tail);
            if (detail.Contains("export needs torch + laya installed", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("ModuleNotFoundError", StringComparison.OrdinalIgnoreCase))
                detail += "\n请先安装导出依赖：pip install torch laya onnx onnxruntime";
            throw new JudgeException($"ONNX 导出失败（退出码 {process.ExitCode}）：\n{detail}");
        }

        foreach (var file in Directory.GetFiles(tempDir))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".onnx.data", StringComparison.OrdinalIgnoreCase))
                File.Move(file, Path.Combine(outDir, name), true);
        }

        Directory.Delete(tempDir, true);

        if (RequiredOnnxFiles.Any(f => !File.Exists(Path.Combine(outDir, f))))
            throw new JudgeException("导出结束但缺少 encoder.onnx / head.onnx，请查看导出日志。");
    }

    private static async Task<string> ResolvePythonAsync(CancellationToken ct)
    {
        foreach (var candidate in new[] { "python", "py" })
        {
            try
            {
                var psi = new ProcessStartInfo(candidate)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("--version");
                using var p = Process.Start(psi);
                if (p is null) continue;
                await p.WaitForExitAsync(ct).ConfigureAwait(false);
                if (p.ExitCode == 0) return candidate;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 试下一个解释器
            }
        }

        throw new JudgeException("找不到 Python（python 或 py）。本地导出需要 Python 3 + torch + laya。");
    }
}

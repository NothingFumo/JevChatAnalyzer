using JevChatAnalyzer.Core.Draft;
using JevChatAnalyzer.Core.Judge;
using JevChatAnalyzer.Core.Messages;
using Xunit;

namespace JevChatAnalyzer.Core.Tests;

public class JudgeModelCatalogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jca-judge-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Catalog_七项模型_id唯一_默认可用()
    {
        Assert.Equal(7, JudgeModelCatalog.All.Count);
        Assert.Equal(JudgeModelCatalog.All.Count,
            JudgeModelCatalog.All.Select(s => s.Id).Distinct().Count());
        Assert.Contains(JudgeModelCatalog.All, s => s.Id == JudgeModelCatalog.DefaultId);
        Assert.Equal(4, JudgeModelCatalog.All.Count(s => s.Runtime == JudgeRuntimeKind.Onnx));
        Assert.Equal(3, JudgeModelCatalog.All.Count(s => s.Runtime == JudgeRuntimeKind.LlamaCpp));
        Assert.Throws<ArgumentException>(() => JudgeModelCatalog.Get("nope"));
    }

    [Fact]
    public void Installer_统计占用并删除模型目录()
    {
        var spec = new JudgeModelSpec("m", "模型", "", 1, JudgeRuntimeKind.Onnx, [], "repo", null,
            [new("a.bin", 1)]);
        var installer = new JudgeModelInstaller(_dir);
        var dir = Path.Combine(_dir, spec.Id);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "a.bin"), new byte[11]);

        Assert.Equal(11, installer.SizeOf(spec));
        installer.Delete(spec);
        Assert.False(Directory.Exists(dir));
        Assert.Equal(0, installer.SizeOf(spec));
    }

    [Fact]
    public void Installer_解包后展平单层目录()
    {
        var root = Path.Combine(_dir, "skejja");
        var inner = Path.Combine(root, "skejja-edge32k-ft6_onnx-int8");
        Directory.CreateDirectory(inner);
        File.WriteAllText(Path.Combine(inner, "model.onnx"), "x");
        File.WriteAllText(Path.Combine(inner, "tokenizer.json"), "x");

        JudgeModelInstaller.FlattenSingleDirectory(root);

        Assert.True(File.Exists(Path.Combine(root, "model.onnx")));
        Assert.True(File.Exists(Path.Combine(root, "tokenizer.json")));
        Assert.False(Directory.Exists(inner));
    }

    [Fact]
    public void Installer_按文件清单判定就绪()
    {
        var spec = new JudgeModelSpec("m", "模型", "", 2, JudgeRuntimeKind.Onnx, [], "repo", null,
            [new("a.bin", 1), new("sub/b.bin", 1)]);
        var installer = new JudgeModelInstaller(_dir);

        Assert.Equal((0, 2), installer.Status(spec));

        Directory.CreateDirectory(Path.Combine(_dir, spec.Id, "sub"));
        File.WriteAllText(Path.Combine(_dir, spec.Id, "a.bin"), "x");
        Assert.Equal((1, 2), installer.Status(spec));
        Assert.False(installer.IsReady(spec));

        File.WriteAllText(Path.Combine(_dir, spec.Id, "sub", "b.bin"), "x");
        Assert.True(installer.IsReady(spec));
    }

    [Theory]
    [InlineData(ModelMirror.Official, "https://huggingface.co/repo/resolve/main/x.bin")]
    [InlineData(ModelMirror.HfMirror, "https://hf-mirror.com/repo/resolve/main/x.bin")]
    public void Resolve_单一镜像只给一个源(ModelMirror mirror, string expected)
    {
        var spec = Spec();
        var url = Assert.Single(JudgeModelInstaller.Resolve(spec, "x.bin", mirror));
        Assert.Equal(expected, url.Url);
    }

    [Fact]
    public void Resolve_Auto先官方后镜像()
    {
        var urls = JudgeModelInstaller.Resolve(Spec(), "x.bin", ModelMirror.Auto);
        Assert.Equal(["huggingface.co", "hf-mirror.com"], urls.Select(u => u.Host));
    }

    [Fact]
    public void Resolve_ModelScope可用时优先且不回退()
    {
        var spec = Spec(modelScope: "org/repo");
        var url = Assert.Single(JudgeModelInstaller.Resolve(spec, "x.bin", ModelMirror.ModelScope));
        Assert.StartsWith("https://modelscope.cn/models/org/repo/", url.Url);

        // 没有 ModelScope 仓库的模型退回官方+镜像
        var fallback = JudgeModelInstaller.Resolve(Spec(modelScope: null), "x.bin", ModelMirror.ModelScope);
        Assert.Equal(2, fallback.Count);
    }

    [Fact]
    public async Task Download_清单未就绪时明确拒绝()
    {
        var spec = new JudgeModelSpec("m", "模型", "", 1, JudgeRuntimeKind.Onnx, [], "repo", null, []);
        var installer = new JudgeModelInstaller(_dir);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            installer.DownloadAsync(spec, ModelMirror.Auto));
    }

    [Fact]
    public async Task RuntimeManager_切换释放旧模型_同一模型不重复加载()
    {
        await using var manager = new JudgeRuntimeManager();
        var first = new FakeRuntime("a");
        var second = new FakeRuntime("b");

        Assert.True(await manager.SwitchAsync("a", () => first));
        Assert.Same(first, manager.Current);
        Assert.True(await manager.SwitchAsync("a", () => throw new InvalidOperationException()));
        Assert.Same(first, manager.Current);

        Assert.True(await manager.SwitchAsync("b", () => second));
        Assert.Same(second, manager.Current);
        Assert.True(first.Disposed);
        Assert.False(second.Disposed);
    }

    [Fact]
    public async Task RuntimeManager_新模型加载失败时旧模型保留()
    {
        await using var manager = new JudgeRuntimeManager();
        var first = new FakeRuntime("a");
        Assert.True(await manager.SwitchAsync("a", () => first));

        Assert.False(await manager.SwitchAsync("b", () => throw new InvalidOperationException("boom")));
        Assert.Same(first, manager.Current);
        Assert.False(first.Disposed);
    }

    private static JudgeModelSpec Spec(string? modelScope = null)
    {
        return new JudgeModelSpec("m", "模型", "", 1, JudgeRuntimeKind.Onnx, [], "repo", modelScope,
            [new("x.bin", 1)]);
    }

    private sealed class FakeRuntime(string id) : IJudgeRuntime
    {
        public string ModelId { get; } = id;

        public bool Disposed { get; private set; }

        public Task<JudgeVerdict> JudgeAsync(JudgeRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<IReadOnlyList<DraftSuggestion>> RerankAsync(JudgeRequest request,
            IReadOnlyList<DraftSuggestion> candidates, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}

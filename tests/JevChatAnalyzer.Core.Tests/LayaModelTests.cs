using JevChatAnalyzer.Core.Judge.Laya;
using Xunit;

namespace JevChatAnalyzer.Core.Tests;

public class LayaModelTests
{
    [Fact]
    public void Directory_空串回退默认目录()
    {
        // 未指定目录（空串/空白/null）是常态，必须回退默认而不是拼出相对路径
        Assert.Equal(LayaModel.DefaultDirectory(), new LayaModel("").Directory);
        Assert.Equal(LayaModel.DefaultDirectory(), new LayaModel("   ").Directory);
        Assert.Equal(LayaModel.DefaultDirectory(), new LayaModel().Directory);
        Assert.Equal(@"D:\models", new LayaModel(@"D:\models").Directory);
    }

    [Fact]
    public void Status_空目录_未就绪且不抛异常()
    {
        var dir = Path.Combine(Path.GetTempPath(), "jca-empty-" + Guid.NewGuid().ToString("N"));
        var status = new LayaModel(dir).Status();

        Assert.False(status.Ready);
        Assert.Equal(0, status.Present);
        Assert.Equal(LayaModel.Files.Length, status.Total);
        Assert.Equal(LayaModel.Files.Length, status.Missing);
    }

    [Fact]
    public void Status_文件齐全_就绪_空文件不算就绪()
    {
        var dir = NewDir();
        try
        {
            WriteFiles(dir, "");
            Assert.False(new LayaModel(dir).Status().Ready); // 0 字节文件不算下载完成

            WriteFiles(dir, "x");
            var status = new LayaModel(dir).Status();
            Assert.True(status.Ready);
            Assert.Equal(LayaModel.Files.Length, status.Present);
            Assert.Equal(0, status.Missing);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static string NewDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "jca-laya-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteFiles(string dir, string content)
    {
        foreach (var relative in LayaModel.Files)
        {
            var path = Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
    }
}

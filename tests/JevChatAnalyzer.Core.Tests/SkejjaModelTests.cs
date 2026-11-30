using JevChatAnalyzer.Core.Judge;
using JevChatAnalyzer.Core.Judge.Skejja;
using Xunit;

namespace JevChatAnalyzer.Core.Tests;

public class SkejjaModelTests
{
    [Fact]
    public void BuildPrompt_与官方格式一致()
    {
        Assert.Equal("<<LABEL>>lower the volume<<LABEL>>raise the volume<<SEP>>turn it down",
            SkejjaModel.BuildPrompt("turn it down", ["lower the volume", "raise the volume"]));
    }

    [Fact]
    public void Catalog_Skejja清单已就绪且为压缩包()
    {
        var spec = JudgeModelCatalog.Get(JudgeModelCatalog.SkejjaId);
        Assert.True(spec.ManifestReady);
        Assert.NotNull(spec.Archive);
        Assert.Contains(spec.Files, f => f.RelativePath == "tokenizer.json");
        Assert.Contains(spec.Files, f => f.RelativePath == "calibration.json");
    }
}

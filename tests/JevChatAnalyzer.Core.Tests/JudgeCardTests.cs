using JevChatAnalyzer.Core.Judge;
using Xunit;

namespace JevChatAnalyzer.Core.Tests;

public class JudgeCardTests
{
    [Fact]
    public void Describe_未下载可下载_不可启用()
    {
        var view = JudgeCard.Describe(0, 6, active: false, busy: false, error: null, size: 0);
        Assert.Equal(JudgeCardStatus.NotDownloaded, view.Status);
        Assert.True(view.CanDownload);
        Assert.False(view.CanActivate);
        Assert.False(view.CanDelete);
    }

    [Fact]
    public void Describe_就绪可启用()
    {
        var view = JudgeCard.Describe(6, 6, active: false, busy: false, error: null, size: 100);
        Assert.Equal(JudgeCardStatus.Ready, view.Status);
        Assert.True(view.CanActivate);
        Assert.False(view.CanDownload);
        Assert.True(view.CanDelete);
    }

    [Fact]
    public void Describe_使用中_只能删除()
    {
        var view = JudgeCard.Describe(6, 6, active: true, busy: false, error: null, size: 100);
        Assert.Equal(JudgeCardStatus.Active, view.Status);
        Assert.False(view.CanActivate);
        Assert.False(view.CanDownload);
        Assert.True(view.CanDelete);
    }

    [Fact]
    public void Describe_处理中_全部禁用()
    {
        var view = JudgeCard.Describe(0, 6, active: false, busy: true, error: null, size: 100);
        Assert.Equal(JudgeCardStatus.Downloading, view.Status);
        Assert.False(view.CanActivate);
        Assert.False(view.CanDownload);
        Assert.False(view.CanDelete);
    }

    [Fact]
    public void Describe_失败保留错误_就绪时仍可启用()
    {
        var view = JudgeCard.Describe(6, 6, active: false, busy: false, error: "网络中断", size: 100);
        Assert.Equal(JudgeCardStatus.Failed, view.Status);
        Assert.True(view.CanActivate);
        Assert.False(view.CanDownload);
        Assert.Equal("网络中断", view.Error);
    }
}

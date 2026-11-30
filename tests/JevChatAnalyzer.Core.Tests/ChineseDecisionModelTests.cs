using JevChatAnalyzer.Core.Judge.ChineseDecision;
using Xunit;

namespace JevChatAnalyzer.Core.Tests;

public class ChineseDecisionModelTests
{
    [Fact]
    public void BuildPrompt_使用hmm_zh_v1布局且不转义中文()
    {
        var prompt = ChineseDecisionModel.BuildPrompt(
            "{\"待分析消息\":\"今晚吃饭吗\"}", "是否有风险？",
            [("无风险", "普通聊天"), ("有风险", "涉及转账")]);

        Assert.StartsWith("<|im_start|>user\n", prompt);
        Assert.Contains("待判断的上下文：\n{\"待分析消息\":\"今晚吃饭吗\"}", prompt);
        Assert.Contains("A: 无风险 — 普通聊天", prompt);
        Assert.Contains("B: 有风险 — 涉及转账", prompt);
        Assert.Contains("只返回候选项对应的字母。", prompt);
        Assert.EndsWith("<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n", prompt);
    }

    [Fact]
    public void BuildPrompt_对象state序列化保留中文()
    {
        var prompt = ChineseDecisionModel.BuildPrompt(new { 待分析消息 = "验证码发我" }, "风险？",
            [("无风险", "普通聊天"), ("有风险", "索要验证码")]);

        Assert.Contains("验证码发我", prompt);
        Assert.DoesNotContain("\\u9A8C", prompt);
    }
}

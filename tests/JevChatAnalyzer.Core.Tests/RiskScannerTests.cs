using JevChatAnalyzer.Core.Judge;
using Xunit;

namespace JevChatAnalyzer.Core.Tests;

public class RiskScannerTests
{
    [Fact]
    public void Scan_英文索要验证码与转账判高风险()
    {
        var answer = RiskScanner.Scan(
            "Please send the verification code and transfer money to this bank card before 5pm.");
        Assert.Equal("高风险", answer.Label);
        Assert.Equal(1.0, answer.Value);
    }

    [Fact]
    public void Scan_普通英文事务不判风险()
    {
        var answer = RiskScanner.Scan("Tomorrow's meeting is at 3pm in the small room.");
        Assert.Equal("无风险", answer.Label);
    }
}

using System.Text.Json;
using JevChatAnalyzer.Core.Judge.Skejja;
using Xunit;

namespace JevChatAnalyzer.Core.Tests;

/// <summary>
///     Skejja 与官方 skejja_infer.py 的数值对照。
///     需要设置 JCA_SKEJJA_BUNDLE 指向官方 tar.gz 解包目录；未设置时跳过（CI 无模型）。
/// </summary>
public class SkejjaParityTests
{
    private static string FixturePath =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "skejja-parity.json");

    [Fact]
    public void Parity_与官方skejja_infer一致()
    {
        var bundle = Environment.GetEnvironmentVariable("JCA_SKEJJA_BUNDLE");
        if (string.IsNullOrWhiteSpace(bundle) || !Directory.Exists(bundle)) return;
        Assert.True(File.Exists(FixturePath), FixturePath);

        using var model = new SkejjaModel(bundle, 4);
        using var doc = JsonDocument.Parse(File.ReadAllText(FixturePath));
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            var text = c.GetProperty("text").GetString()!;
            switch (c.GetProperty("kind").GetString())
            {
                case "choice":
                {
                    var options = c.GetProperty("options").EnumerateArray()
                        .Select(e => e.GetString()!).ToArray();
                    var expected = c.GetProperty("probabilities").EnumerateArray()
                        .Select(e => e.GetDouble()).ToArray();
                    var actual = model.Choice(text, options);
                    var best = actual.Select((p, i) => (p, i)).MaxBy(x => x.p).i;
                    Assert.Equal(c.GetProperty("label").GetInt32(), best);
                    for (var i = 0; i < expected.Length; i++)
                        Assert.InRange(Math.Abs(actual[i] - expected[i]), 0, 0.02);
                    break;
                }
                case "noul":
                {
                    var question = c.GetProperty("question").GetString()!;
                    var expected = c.GetProperty("probability").GetDouble();
                    var actual = model.Noul(text, question);
                    Assert.InRange(Math.Abs(actual - expected), 0, 0.05);
                    break;
                }
                case "score":
                {
                    var levels = c.GetProperty("levels").EnumerateArray()
                        .Select(e => e.GetString()!).ToArray();
                    var values = c.GetProperty("values").EnumerateArray()
                        .Select(e => e.GetDouble()).ToArray();
                    var (value, _) = model.Score(text, levels, values);
                    Assert.InRange(Math.Abs(value - c.GetProperty("value").GetDouble()), 0, 0.05);
                    break;
                }
            }
        }
    }
}

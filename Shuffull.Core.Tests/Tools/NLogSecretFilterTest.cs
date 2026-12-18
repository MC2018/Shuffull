using System.Xml.Linq;
using NLog;
using NLog.Conditions;
using Shuffull.Core.Tests.Infrastructure;

namespace Shuffull.Core.Tests.Tools;

/// <summary>
/// nlog.config drops log lines that carry a credential in a URL: the playback hub's <c>access_token=</c> (Shuffull#6),
/// a stream link's <c>sig=</c> and the OAuth code redirected back to Alexa (Shuffull#157). Reads the checked-in file's
/// conditions and evaluates them, without loading the config (its internal log settings write files).
/// </summary>
public class NLogSecretFilterTest
{
    private static List<(string Rule, ConditionExpression Condition)> IgnoreConditions()
    {
        XNamespace ns = "http://www.nlog-project.org/schemas/NLog.xsd";
        var config = XDocument.Load(Path.Combine(RepoPaths.Root(), "Shuffull.Api", "nlog.config"));
        return config.Descendants(ns + "logger")
            .SelectMany(rule => rule.Descendants(ns + "when")
                .Where(when => (string?)when.Attribute("action") == "Ignore")
                .Select(when => ((string)rule.Attribute("writeTo")!, ConditionParser.ParseExpression((string)when.Attribute("condition")!))))
            .ToList();
    }

    private static bool Dropped(IEnumerable<ConditionExpression> conditions, string message)
    {
        var logEvent = new LogEventInfo(LogLevel.Info, "test", message);
        return conditions.Any(condition => condition.Evaluate(logEvent) is true);
    }

    [Theory]
    [InlineData("Request starting HTTP/1.1 GET http://shuffull-api:7117/hubs/playback?id=x&access_token=eyJ.a.b - - -")]
    [InlineData("Request starting HTTP/1.1 GET http://shuffull-api:7117/api/v1/stream/song-1?exp=1798000000&sig=abc_DEF - - -")]
    [InlineData("Executing RedirectResult, redirecting to https://pitangui.amazon.com/api/skill/link/M1?code=abc&state=xyz.")]
    [InlineData("Executing RedirectResult, redirecting to https://example.test/cb?state=xyz&code=abc.")]
    public void EveryFileRule_DropsALineCarryingACredential(string message)
    {
        var byRule = IgnoreConditions().GroupBy(c => c.Rule).ToList();
        Assert.Equal(2, byRule.Count); // allfile and ownFile-web

        Assert.All(byRule, rule => Assert.True(Dropped(rule.Select(c => c.Condition), message), $"{rule.Key} keeps: {message}"));
    }

    [Theory]
    [InlineData("Request finished HTTP/1.1 GET http://shuffull-api:7117/api/v1/play-queue/previous?source=library&songId=s1 - 200")]
    [InlineData("Executing RedirectResult, redirecting to https://example.test/cb?error=access_denied&state=xyz.")]
    [InlineData("Response status code 404 for song-1")]
    public void OrdinaryLines_AreKept(string message)
    {
        Assert.False(Dropped(IgnoreConditions().Select(c => c.Condition), message));
    }
}

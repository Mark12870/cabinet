using System.Xml.Linq;
using Cabinet.Ci;

namespace Cabinet.Core.Tests;

public class ScenarioFailuresTests
{
    private static readonly XNamespace Ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    [Fact]
    public void EveryAttemptThatDidNotPassIsListedWithTheLastLinesOfItsMessage()
    {
        var directory = TestRoot.Create(nameof(EveryAttemptThatDidNotPassIsListedWithTheLastLinesOfItsMessage));
        var trx = Write(directory, ("GadgetScenario.Plays", "Passed", ""));
        Write(Path.Combine(directory, "Retries", "abc", "1"),
            ("GadgetScenario.Plays", "Failed", "installing\n\nstderr:\ncabinet: could not download https://example.com/a.zip\nexit: 1\n"),
            ("WidgetScenario.Opens", "Skipped", "Widget's vendor is unavailable: curl: (28)"));
        Write(Path.Combine(directory, "Retries", "abc", "2"), ("GadgetScenario.Plays", "Passed", ""));

        Assert.Equal(
            [
                "attempt 1  Failed  GadgetScenario.Plays",
                "    cabinet: could not download https://example.com/a.zip",
                "    exit: 1",
                "attempt 1  Skipped  WidgetScenario.Opens",
                "    Widget's vendor is unavailable: curl: (28)",
            ],
            ScenarioReport.Failures([trx]));
    }

    private static string Write(string directory, params (string Test, string Outcome, string Message)[] results)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "runtime.trx");
        new XDocument(
            new XElement(Ns + "TestRun",
                new XElement(Ns + "Results",
                    results.Select(result => new XElement(Ns + "UnitTestResult",
                        new XAttribute("testName", "Cabinet.Runtime.Tests.Scenarios." + result.Test),
                        new XAttribute("outcome", result.Outcome),
                        new XElement(Ns + "Output",
                            new XElement(Ns + "ErrorInfo", new XElement(Ns + "Message", result.Message)))))))).Save(path);
        return path;
    }
}

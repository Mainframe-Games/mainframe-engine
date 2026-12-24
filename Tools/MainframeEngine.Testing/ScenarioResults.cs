using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;

namespace MainframeEngine.Testing;

/// <summary>What <c>mfe test</c> writes as <c>results.json</c> (docs/tools/scenario-tests.md#results).</summary>
public sealed class ScenarioResults
{
    public const int CurrentFormat = 1;

    public int Format { get; set; } = CurrentFormat;
    public bool Passed { get; set; }

    /// <summary>The device the scenarios ran on; null when none had a renderer.</summary>
    public RunDevice? Device { get; set; }

    public double Seconds { get; set; }
    public List<ScenarioResult> Scenarios { get; set; } = [];

    public string ToJson() => JsonSerializer.Serialize(this, ScenarioJsonContext.Default.ScenarioResults);

    /// <summary>The same as JUnit XML, which CI services show.</summary>
    public void WriteJUnit(string path)
    {
        static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        using var xml = XmlWriter.Create(path, new XmlWriterSettings { Indent = true });
        xml.WriteStartElement("testsuite");
        xml.WriteAttributeString("name", "mfe test");
        xml.WriteAttributeString("tests", Scenarios.Count.ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("failures", Scenarios.Count(static s => !s.Passed).ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("time", Number(Seconds));
        foreach (var scenario in Scenarios)
        {
            xml.WriteStartElement("testcase");
            xml.WriteAttributeString("classname", "scenarios");
            xml.WriteAttributeString("name", scenario.Name);
            xml.WriteAttributeString("time", Number(scenario.Seconds));
            if (!scenario.Passed)
            {
                xml.WriteStartElement("failure");
                xml.WriteAttributeString("message", Printable(scenario.Failures.FirstOrDefault() ?? ""));
                xml.WriteString(Printable(string.Join('\n', scenario.Failures)));
                xml.WriteEndElement();
            }

            if (scenario.Notes.Count > 0)
                xml.WriteElementString("system-out", Printable(string.Join('\n', scenario.Notes)));
            xml.WriteEndElement();
        }

        xml.WriteEndElement();
    }

    // A game's log may have characters that XML cannot hold.
    private static string Printable(string text) => string.Concat(text.Select(static c => XmlConvert.IsXmlChar(c) ? c : '?'));
}

/// <summary>One scenario's run, judged.</summary>
public sealed class ScenarioResult
{
    public string Name { get; set; } = "";
    public bool Passed => Failures.Count == 0;
    public double Seconds { get; set; }

    /// <summary>The run's exit code (docs/tools/run-reports.md#exit-codes).</summary>
    public int ExitCode { get; set; }

    /// <summary>One sentence for each thing that is wrong.</summary>
    public List<string> Failures { get; set; } = [];

    /// <summary>What a person should know although it did not fail: a picture without a golden, or a new one.</summary>
    public List<string> Notes { get; set; } = [];

    public List<PictureResult> Pictures { get; set; } = [];
    public List<CounterResult> Counters { get; set; } = [];

    /// <summary>The run's folder: its report, log, console and pictures.</summary>
    public string Folder { get; set; } = "";
}

public sealed class PictureResult
{
    public int Frame { get; set; }

    /// <summary><c>same</c>, <c>different</c>, <c>noGolden</c>, <c>missing</c> (the run ended before), or <c>recorded</c> (with <c>--update</c>).</summary>
    public string Status { get; set; } = "";

    public string Golden { get; set; } = "";
    public string Actual { get; set; } = "";

    /// <summary>The differing pixels in red; null unless <see cref="Status"/> is <c>different</c>.</summary>
    public string? Diff { get; set; }

    public double DifferingPercent { get; set; }
}

public sealed class CounterResult
{
    public string Name { get; set; } = "";

    /// <summary>The most in any frame; null when the run has no such counter.</summary>
    public long? Max { get; set; }

    public long Limit { get; set; }
    public bool Passed { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(Scenario))]
[JsonSerializable(typeof(ScenarioResults))]
[JsonSerializable(typeof(PerfBaseline))]
[JsonSerializable(typeof(PerfResults))]
internal sealed partial class ScenarioJsonContext : JsonSerializerContext;

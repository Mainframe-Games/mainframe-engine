using MainframeEngine;
using MainframeEngine.UI.Rml;

namespace Demo;

/// <summary>The Sky &amp; Clouds scene's controls: time of day, cloud coverage, wind speed and the shadows' strength.</summary>
public sealed class SkyCloudsPanel : UiDocument
{
    private RmlDataModel? _model;

    public SkyCloudsPanel()
    {
        Source = "Assets/SkyClouds/panel.rml";
        AutoFocus = false;
    }

    private Node3D Scene => (Node3D)Parent!.Parent!;
    private DayNightCycle Cycle => Scene.GetNode<DayNightCycle>("Cycle");
    private Sky Sky => Scene.GetNode<WorldEnvironment>("Environment").Sky!;

    protected override void OnReady() =>
        _model = CreateDataModel("skyclouds")
            .Bind("time", this, static d => d.Cycle.TimeOfDay, static (d, v) => d.Cycle.TimeOfDay = v)
            .Bind("coverage", this, static d => d.Sky.CloudCoverage, static (d, v) => d.Sky.CloudCoverage = v)
            .Bind("wind", this, static d => d.Sky.CloudWindSpeed, static (d, v) => d.Sky.CloudWindSpeed = v)
            .Bind("shadows", this, static d => d.Sky.CloudShadowStrength, static (d, v) => d.Sky.CloudShadowStrength = v);
}

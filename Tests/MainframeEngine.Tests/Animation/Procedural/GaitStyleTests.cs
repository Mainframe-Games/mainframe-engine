namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.1b: built-in styles exist, and a style saves to and loads from a <c>.mfres</c>.</summary>
[Collection(nameof(Scene.SerialResources))]
public class GaitStyleTests
{
    [Fact]
    public void BuiltInStylesAreNamedAndOrdered()
    {
        foreach (var gait in Enum.GetValues<Gait>())
        {
            var style = GaitStyle.Create(gait);
            Assert.Equal(gait.ToString().ToLowerInvariant(), style.ResourceName);
            Assert.InRange(style.DefaultSpeed, style.MinSpeed, style.MaxSpeed);
        }

        Assert.NotSame(GaitStyle.Create(Gait.Walk), GaitStyle.Create(Gait.Walk));
        Assert.Equal(GaitStyle.Create(Gait.Walk).MaxSpeed, GaitStyle.Create(Gait.Run).MinSpeed);
        Assert.True(GaitStyle.Create(Gait.Limp).Asymmetry > 0f);
    }

    [Fact]
    public void AStyleRoundTripsThroughAnMfres()
    {
        var project = Path.Combine(Path.GetTempPath(), "mf-gait-" + Guid.NewGuid().ToString("N"));
        var previous = AssetDatabase.Current;
        Directory.CreateDirectory(Path.Combine(project, AssetDatabase.ContentFolder));
        AssetDatabase.Current = new AssetDatabase(project);
        ResourceLoader.ClearCache();
        try
        {
            var style = GaitStyle.Create(Gait.Limp);
            style.Asymmetry = 0.8f;
            style.TrackWidth = 0.21f;
            var uid = ResourceSaver.Save(style, Path.Combine(project, AssetDatabase.ContentFolder, "my_limp.mfres"));

            ResourceLoader.ClearCache();
            var loaded = ResourceLoader.Load<GaitStyle>(uid);
            Assert.Equal(0.8f, loaded.Asymmetry);
            Assert.Equal(0.21f, loaded.TrackWidth);
            Assert.Equal(style.DefaultSpeed, loaded.DefaultSpeed);
            Assert.Equal(style.Evaluate(0.8f, 0.9f).Cadence, loaded.Evaluate(0.8f, 0.9f).Cadence);
            loaded.Release();
        }
        finally
        {
            ResourceLoader.ClearCache();
            AssetDatabase.Current = previous;
            Directory.Delete(project, recursive: true);
        }
    }
}

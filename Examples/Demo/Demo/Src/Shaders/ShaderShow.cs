using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>On the page with the controls of the shaders.</summary>
[Component]
public struct ShaderPanel;

/// <summary>A prop that dissolves and comes back.</summary>
[Component]
public struct Dissolving
{
    /// <summary>Where in the cycle it starts, 0 to 1.</summary>
    public float Phase;
}

/// <summary>Stalks that sway in the wind.</summary>
[Component]
public struct Swaying;

/// <summary>What the page asks of the materials.</summary>
public struct ShaderShow
{
    /// <summary>The props dissolve and come back on their own; else <see cref="Dissolve"/> holds them.</summary>
    public bool Animate;

    /// <summary>0 solid, 1 gone.</summary>
    public float Dissolve;

    /// <summary>The stalks' <c>sway</c>.</summary>
    public float Wind;

    /// <summary>What is left of the last hit's flash, from 1.</summary>
    public float Flash;

    internal float Time;
}

/// <summary>
/// The Shaders scene's controls, all through <see cref="ShaderMaterial.SetShaderParameter"/>: the wind's strength, the props' dissolve (cycling, or held by the slider) and
/// a hit flash that fades out.
/// </summary>
public static partial class ShaderShowSystems
{
    /// <summary>Seconds of one dissolve cycle (solid → gone → solid).</summary>
    public const float CycleSeconds = 6f;

    /// <summary>Seconds a hit flash takes to fade.</summary>
    public const float FlashSeconds = 0.4f;

    private static readonly StringName s_animate = "animate", s_dissolve = "dissolve", s_wind = "wind", s_hit = "hit";

    public static void AddTo(SceneTree tree)
    {
        tree.World.SetResource(default(ShaderShow));
        AddSystems(tree.Schedules);
    }

    [System]
    [With(typeof(ShaderPanel))]
    private static void Read(Entity page, EventReader<UiAction> actions, ResMut<UiPages> pages, ResMut<ShaderShow> show, Res<ScheduleTime> time)
    {
        var values = pages.Value[page];
        ref var now = ref show.Value;
        now.Animate = values.Get(s_animate, true);
        now.Dissolve = values.Get(s_dissolve, 0.4f);
        now.Wind = values.Get(s_wind, 0.4f);
        now.Time += (float)time.Value.Delta;
        now.Flash = MathF.Max(0f, now.Flash - (float)time.Value.Delta / FlashSeconds);
        foreach (ref readonly var it in actions)
        {
            if (it.Action == s_hit)
                now.Flash = 1f;
        }
    }

    [System, After(typeof(ShaderShowSystems), nameof(Read))]
    [With(typeof(Swaying))]
    private static void Sway(in MultiMeshInstance stalks, Res<ShaderShow> show) =>
        (stalks.Material.Value as ShaderMaterial)?.SetShaderParameter("sway", show.Value.Wind);

    [System, After(typeof(ShaderShowSystems), nameof(Read))]
    private static void Dissolve(in Dissolving prop, in MeshInstance mesh, Res<ShaderShow> show)
    {
        if (mesh.Material.Value is not ShaderMaterial material)
            return;
        // Smooth in and out: most of the cycle solid or nearly gone, the edge sweeping through between.
        ref readonly var now = ref show.Value;
        var progress = now.Animate ? 0.5f - 0.5f * MathF.Cos((now.Time / CycleSeconds + prop.Phase) * MathF.Tau) : now.Dissolve;
        material.SetShaderParameter("progress", progress * 1.02f);
        material.SetShaderParameter("hit_flash", new Vector4(1f, 0.35f, 0.3f, now.Flash * 0.8f));
    }
}

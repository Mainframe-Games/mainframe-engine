using MainframeEngine;

namespace Demo;

/// <summary>A scene of the nav bar.</summary>
/// <param name="Build">Makes what its file has (docs/assets/entity-scenes.md).</param>
public sealed record DemoSceneInfo(string Id, string Title, string Category, string Icon, string Path, Func<EntityScene> Build);

/// <summary>A nav-bar category: the top row's tabs, each holding a few scenes (the second row).</summary>
public sealed record DemoCategoryInfo(string Id, string Title);

/// <summary>The Demo's scenes, in nav-bar order (grouped by category).</summary>
public static class DemoScenes
{
    private static DemoSceneInfo Scene(string id, string title, string category, string icon, Func<EntityScene> build) =>
        new(id, title, category, icon, $"Assets/Scenes/{id}.mfscene", build);

    public static IReadOnlyList<DemoCategoryInfo> Categories { get; } =
    [
        new("3d", "3D"),
        new("2d", "2D"),
        new("physics", "Physics"),
        new("animation", "Animation"),
        new("audio", "Audio"),
        new("ui", "UI"),
    ];

    public static IReadOnlyList<DemoSceneInfo> All { get; } =
    [
        Scene("basic_3d", "Basic 3D", "3d", "cube", Basic3DScene.Build),
        Scene("particles", "Particles", "3d", "flame", ParticlesScene.Build),
        Scene("shaders", "Shaders", "3d", "palette", ShadersScene.Build),
        Scene("sky_clouds", "Sky & Clouds", "3d", "sun", SkyCloudsScene.Build),
        Scene("navigation_3d", "Navigation A* 3D", "3d", "route", Navigation3DScene.Build),
        Scene("navmesh_3d", "Navigation Mesh 3D", "3d", "vector-triangle", NavigationMesh3DScene.Build),
        Scene("basic_2d", "Basic 2D", "2d", "square", Basic2DScene.Build),
        Scene("sprites_2d", "Sprites 2D", "2d", "slideshow", Sprites2DScene.Build),
        Scene("tiles_2d", "Tiles 2D", "2d", "grid-pattern", Tiles2DScene.Build),
        Scene("navigation_2d", "Navigation A* 2D", "2d", "route", Navigation2DScene.Build),
        Scene("navmesh_2d", "Navigation Mesh 2D", "2d", "polygon", NavigationMesh2DScene.Build),
        Scene("paths_2d", "Paths 2D", "2d", "route-2", Paths2DScene.Build),
        Scene("physics_2d", "Physics 2D", "physics", "circles", Physics2DScene.Build),
        Scene("physics_3d", "Physics 3D", "physics", "box", Physics3DScene.Build),
        Scene("paths_3d", "Paths 3D", "physics", "route-2", Paths3DScene.Build),
        Scene("spine", "Spine", "animation", "run", SpineScene.Build),
        Scene("animation_3d", "Animation 3D", "animation", "bone", Animation3DScene.Build),
        Scene("procedural_locomotion", "Procedural Walk", "animation", "run", ProceduralLocomotionScene.Build),
        Scene("audio_2d", "Audio 2D", "audio", "volume", Audio2DScene.Build),
        Scene("audio_3d", "Audio 3D", "audio", "headphones", Audio3DScene.Build),
        Scene("adaptive_music", "Music", "audio", "playlist", AdaptiveMusicScene.Build),
        Scene("ui", "UI", "ui", "layout", UiScene.Build),
        Scene("world_ui", "World UI", "ui", "map-pin", WorldUiScene.Build),
    ];

    public static DemoSceneInfo? ById(string id) => All.FirstOrDefault(s => s.Id == id);

    /// <summary>The scene that is current in <paramref name="tree"/>, or null for none of these.</summary>
    public static DemoSceneInfo? CurrentIn(SceneTree tree) => tree.CurrentScenePath is { } path ? All.FirstOrDefault(s => s.Path == path) : null;

    /// <summary>The index of <paramref name="categoryId"/> in <see cref="Categories"/>, or -1.</summary>
    public static int CategoryIndex(string categoryId)
    {
        for (var i = 0; i < Categories.Count; i++)
        {
            if (Categories[i].Id == categoryId)
                return i;
        }
        return -1;
    }
}

using MainframeEngine;

namespace Demo;

/// <summary>A scene of the nav bar. One of nodes has <paramref name="Nodes"/>, one of entities <paramref name="Entities"/> (docs/assets/entity-scenes.md).</summary>
public sealed record DemoSceneInfo(string Id, string Title, string Category, string Icon, string Path, Func<Node>? Nodes, Func<EntityScene>? Entities)
{
    /// <summary>The scene as its file has it.</summary>
    /// <param name="uid">The file's UID.</param>
    public byte[] ToJson(string uid)
    {
        if (Entities is not null)
            return Entities().ToJson(uid);
        var root = Nodes!();
        try
        {
            return SceneSaver.ToJson(root, uid);
        }
        finally
        {
            root.Free();
        }
    }

    /// <summary>Writes the file.</summary>
    /// <returns>Its UID.</returns>
    public string Save(string path)
    {
        if (Entities is not null)
            return Entities().Save(path);
        var root = Nodes!();
        try
        {
            return SceneSaver.Save(root, path);
        }
        finally
        {
            root.Free();
        }
    }
}

/// <summary>A nav-bar category: the top row's tabs, each holding a few scenes (the second row).</summary>
public sealed record DemoCategoryInfo(string Id, string Title);

/// <summary>The Demo's scenes, in nav-bar order (grouped by category). The root node of a scene of nodes is named after its id.</summary>
public static class DemoScenes
{
    private static DemoSceneInfo Scene(string id, string title, string category, string icon, Func<Node> build) =>
        new(id, title, category, icon, $"Assets/Scenes/{id}.mfscene", build, null);

    private static DemoSceneInfo EntityScene(string id, string title, string category, string icon, Func<EntityScene> build) =>
        new(id, title, category, icon, $"Assets/Scenes/{id}.mfscene", null, build);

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
        EntityScene("basic_3d", "Basic 3D", "3d", "cube", Basic3DScene.Build),
        EntityScene("particles", "Particles", "3d", "flame", ParticlesScene.Build),
        EntityScene("shaders", "Shaders", "3d", "palette", ShadersScene.Build),
        EntityScene("sky_clouds", "Sky & Clouds", "3d", "sun", SkyCloudsScene.Build),
        EntityScene("navigation_3d", "Navigation 3D", "3d", "route", Navigation3DScene.Build),
        EntityScene("navmesh_3d", "Navigation Mesh 3D", "3d", "vector-triangle", NavigationMesh3DScene.Build),
        EntityScene("basic_2d", "Basic 2D", "2d", "square", Basic2DScene.Build),
        EntityScene("sprites_2d", "Sprites 2D", "2d", "slideshow", Sprites2DScene.Build),
        EntityScene("tiles_2d", "Tiles 2D", "2d", "grid-pattern", Tiles2DScene.Build),
        EntityScene("navigation_2d", "Navigation 2D", "2d", "route", Navigation2DScene.Build),
        EntityScene("navmesh_2d", "Navigation Mesh 2D", "2d", "polygon", NavigationMesh2DScene.Build),
        EntityScene("paths_2d", "Paths 2D", "2d", "route-2", Paths2DScene.Build),
        EntityScene("physics_2d", "Physics 2D", "physics", "circles", Physics2DScene.Build),
        EntityScene("physics_3d", "Physics 3D", "physics", "box", Physics3DScene.Build),
        EntityScene("paths_3d", "Paths 3D", "physics", "route-2", Paths3DScene.Build),
        EntityScene("spine", "Spine", "animation", "run", SpineScene.Build),
        EntityScene("animation_3d", "Animation 3D", "animation", "bone", Animation3DScene.Build),
        EntityScene("procedural_locomotion", "Procedural Walk", "animation", "run", ProceduralLocomotionScene.Build),
        EntityScene("audio_2d", "Audio 2D", "audio", "volume", Audio2DScene.Build),
        EntityScene("audio_3d", "Audio 3D", "audio", "headphones", Audio3DScene.Build),
        EntityScene("adaptive_music", "Music", "audio", "playlist", AdaptiveMusicScene.Build),
        EntityScene("ui", "UI", "ui", "layout", UiScene.Build),
        EntityScene("world_ui", "World UI", "ui", "map-pin", WorldUiScene.Build),
    ];

    public static DemoSceneInfo? ById(string id) => All.FirstOrDefault(s => s.Id == id);

    public static DemoSceneInfo? ByRootName(string? name) => name is null ? null : All.FirstOrDefault(s => s.Id == name);

    /// <summary>The scene that is current in <paramref name="tree"/>, from a file or built from its nodes; null for none of these.</summary>
    public static DemoSceneInfo? CurrentIn(SceneTree tree) =>
        ByRootName(tree.CurrentScene?.Name) ?? All.FirstOrDefault(s => s.Entities is not null && s.Path == tree.CurrentScenePath);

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

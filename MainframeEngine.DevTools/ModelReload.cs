namespace MainframeEngine.DevTools;

/// <summary>
/// A model whose file changed keeps its meshes, skins, bones and clips as objects and gives them the new content (docs/assets/hot-reload.md#models). So all that shows
/// one shows the new version, also what the game spawned itself.
/// </summary>
internal static class ModelReload
{
    /// <summary>The new version of a model, made from the objects of <paramref name="before"/> where it has the same part.</summary>
    public static EntityScene Keep(ModelPart before, EntityScene now)
    {
        var parts = new Dictionary<string, ModelPart>(StringComparer.Ordinal);
        foreach (var part in PartsOf(before))
            parts[before.PathTo(part)!] = part;

        var kept = new Dictionary<Resource, Resource>(ReferenceEqualityComparer.Instance); // new to old: parts can share a mesh
        var model = now.Model!;
        foreach (var part in PartsOf(model))
        {
            if (!parts.TryGetValue(model.PathTo(part)!, out var old) || old.Kind != part.Kind)
                continue;
            part.Mesh = Take(old.Mesh, part.Mesh, kept, static (from, to) =>
            {
                if (from is not ArrayMesh source || to is not ArrayMesh target)
                    return false;
                target.Surfaces = source.Surfaces;
                target.CustomBounds = source.CustomBounds;
                return true;
            });
            part.Skin = Take(old.Skin, part.Skin, kept, static (from, to) =>
            {
                (to.BindNames, to.BindPoses) = (from.BindNames, from.BindPoses);
                return true;
            });
            part.Rig = Take(old.Rig, part.Rig, kept, static (from, to) =>
            {
                (to.BoneNames, to.BoneParents, to.BoneRests) = (from.BoneNames, from.BoneParents, from.BoneRests);
                return true;
            });
            for (var i = 0; i < part.Libraries.Count && i < old.Libraries.Count; i++)
            {
                part.Libraries[i] = Take(old.Libraries[i], part.Libraries[i], kept, static (from, to) =>
                {
                    if (from.IsExternal || to.IsExternal)
                        return false;
                    ResourceLoader.CopyInto(from, to); // a clip that is playing plays on
                    return true;
                })!;
            }
        }

        var scene = EntityScene.FromModel(model);
        (scene.ResourcePath, scene.Uid, scene.Dependencies) = (now.ResourcePath, now.Uid, now.Dependencies);
        return scene;
    }

    // The old object with the content of the new one, or the new one where that does not work.
    private static T? Take<T>(T? old, T? now, Dictionary<Resource, Resource> kept, Func<T, T, bool> copy)
        where T : Resource
    {
        if (old is null || now is null || ReferenceEquals(old, now))
            return now;
        if (kept.TryGetValue(now, out var already))
            return (T)already;
        if (kept.ContainsValue(old) || !copy(now, old))
            return now;
        kept.Add(now, old);
        return old;
    }

    private static IEnumerable<ModelPart> PartsOf(ModelPart part) => part.Children.SelectMany(PartsOf).Prepend(part);
}

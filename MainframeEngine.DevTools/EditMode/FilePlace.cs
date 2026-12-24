using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.DevTools;

/// <summary>Where a file has an entity. It is asked when the entity is changed, because the scene can be gone by the time that is written.</summary>
/// <param name="Name">What the list of entities calls it.</param>
/// <param name="Path">Its name after those that it is attached to: <c>house/door</c>.</param>
/// <param name="Scene">The scene file; null for an entity that is not from the file of the current scene.</param>
/// <param name="Id">What the file calls it, or null.</param>
/// <param name="Entry">Its place in the list of the file; -1 for one within a scene or model within the scene.</param>
/// <param name="Entries">How long that list is.</param>
internal sealed record FilePlace(string Name, string Path, string? Scene, string? Id, int Entry, int Entries)
{
    /// <summary>It is part of a scene or a model within the scene, and not the root of that.</summary>
    public bool IsWithin => Scene is not null && Entry < 0;

    public static FilePlace Of(World world, Entity entity)
    {
        var name = EntityList.NameOf(world, entity);
        var path = name;
        for (var above = EntityList.ParentOf(world, entity); !above.IsNull && world.IsAlive(above); above = EntityList.ParentOf(world, above))
        {
            if (EntityList.NameOf(world, above) is var over && !path.StartsWith(over + "/", StringComparison.Ordinal))
                path = $"{over}/{path}";
        }

        var level = world.HasResource<SceneEntities>() ? world.Resource<SceneEntities>() : SceneEntities.None;
        var number = Array.IndexOf(level.Numbered, entity);
        if (level.Path is not { } file || number < 0 || level.Scene is not { Model: null } scene)
            return new FilePlace(name, path, null, null, -1, 0);

        // Each scene within the scene is one entry, whatever number of entities it has.
        var instances = new Dictionary<int, SceneInstance>();
        foreach (var instance in scene.Instances)
        {
            foreach (var part in instance.Numbers)
                instances[part] = instance;
        }

        var (entry, entries) = (-1, 0);
        SceneInstance? last = null;
        foreach (var each in scene.Order)
        {
            var instance = instances.GetValueOrDefault(each);
            if (instance is null || !ReferenceEquals(instance, last))
                entries++;
            last = instance;
            if (each == number && (instance is null || instance.Numbers[instance.Scene.Prefab.Root] == number))
                entry = entries - 1;
        }

        return new FilePlace(name, path, file, level.NameOf(entity) is { Length: > 0 } id ? id : null, entry, entries);
    }
}

/// <summary>Knows which file a resource is written in, under which key. Scenes keep what they made of their files only until they are read again, so it is noted here.</summary>
internal static class ResourceFiles
{
    private static readonly ConditionalWeakTable<Resource, Tuple<string, string>> s_known = [];

    /// <summary>The file, and the key in its table of resources; the key is empty for a file of its own. Null for a resource from a model or from code.</summary>
    public static (string File, string Key)? Find(Resource resource)
    {
        if (resource.ResourcePath is { } path)
            return FileExtensions.Matches(path, FileExtensions.Resource) ? (path, "") : null;
        if (!s_known.TryGetValue(resource, out var known))
        {
            foreach (var file in ResourceLoader.CachedResources())
                Remember(file);
            s_known.TryGetValue(resource, out known);
        }

        return known is null ? null : (known.Item1, known.Item2);
    }

    public static void Remember(Resource file)
    {
        if (file.Dependencies is not { } table || file.ResourcePath is not { } path)
            return;
        foreach (var (key, resource) in table.Resolved)
        {
            if (!resource.IsExternal)
                s_known.AddOrUpdate(resource, Tuple.Create(path, key));
        }
    }
}

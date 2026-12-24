using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <content>Scenes of entities as the current scene (docs/assets/entity-scenes.md#changing-scenes).</content>
public sealed partial class SceneTree
{
    private EntityScene? _entityScene;
    private EntityScene? _pendingEntityScene;
    private Query? _withScene;

    /// <summary>The file of the current scene, of nodes or of entities; null for none, and for one that was built in code.</summary>
    public string? CurrentScenePath => CurrentScene is { } scene ? scene.SceneFilePath : _entityScene?.ResourcePath;

    /// <summary>The current scene, whatever it is of; another object after every change.</summary>
    internal object? CurrentSceneObject => CurrentScene ?? (object?)(_entityScene is null ? null : World.Resource<SceneEntities>());

    /// <summary>
    /// Replaces the current scene, of nodes or of entities, with the entities of <paramref name="scene"/>, at the moment that <see cref="ChangeScene(Node)"/> would.
    /// They are in the world resource <see cref="SceneEntities"/>, and <see cref="CurrentScene"/> is null. When the scene is replaced in turn, they are despawned with
    /// everything attached to them, and its <see cref="EntityScene.Environment"/> goes. What systems spawned beside them stays, but for what has a <see cref="WithScene"/>.
    /// </summary>
    /// <param name="scene">The scene. The tree has its loader reference from here on.</param>
    public void ChangeScene(EntityScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ObjectDisposedException.ThrowIf(_shutDown, this);
        CancelSceneLoad();
        if (!_inTick && _inputDepth == 0)
        {
            ChangeSceneNow(scene);
            return;
        }

        _pendingScene?.Free();
        _pendingScene = null;
        DropPendingEntityScene();
        _pendingEntityScene = scene;
    }

    private void ChangeSceneNow(EntityScene scene)
    {
        _pendingScene?.Free();
        _pendingScene = null;
        DropPendingEntityScene();
        FreeCurrentScene();
        _entityScene = scene;
        World.SetResource(scene.Spawn(World));
    }

    private void DropPendingEntityScene()
    {
        Release(_pendingEntityScene);
        _pendingEntityScene = null;
    }

    private void DespawnEntityScene()
    {
        if (_world is not null)
            DespawnWithScene();
        if (_entityScene is not { } scene)
            return;
        World.Resource<SceneEntities>().Despawn(World);
        World.SetResource(SceneEntities.None);
        if (scene.Environment is { } environment && ReferenceEquals(World.Resource<SceneEnvironment>(), environment))
            World.SetResource<SceneEnvironment>(null!); // no environment, as before the scene; a game's own stays
        ReleaseEntityScene();
    }

    private void DespawnWithScene()
    {
        _withScene ??= World.Query<WithScene>();
        if (_withScene.IsEmpty)
            return;
        var leaving = new List<Entity>(_withScene.EntityCount);
        foreach (var chunk in _withScene)
            leaving.AddRange(chunk.Entities);
        World.Hierarchy.Despawn(CollectionsMarshal.AsSpan(leaving));
    }

    private void ReleaseEntityScene()
    {
        Release(_entityScene);
        _entityScene = null;
    }

    private static void Release(EntityScene? scene)
    {
        Resource? loaded = scene?.Model is { } model ? model : scene; // the entities of a model are released through it
        if (loaded is { ReferenceCount: > 0 })
            loaded.Release();
    }
}

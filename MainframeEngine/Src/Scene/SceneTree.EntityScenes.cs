using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <content>The current scene (docs/assets/entity-scenes.md#changing-scenes).</content>
public sealed partial class SceneTree
{
    private EntityScene? _entityScene;
    private EntityScene? _pendingEntityScene;
    private Query? _withScene;

    /// <summary>The file of the current scene; null for none, and for one that was built in code.</summary>
    public string? CurrentScenePath => _entityScene?.ResourcePath;

    /// <summary>The entities of the current scene, another object after every change; null for none.</summary>
    internal SceneEntities? CurrentSceneEntities => _entityScene is null ? null : World.Resource<SceneEntities>();

    /// <summary>
    /// Replaces the current scene with the entities of <paramref name="scene"/>, which are in the world resource <see cref="SceneEntities"/> then. During a <see cref="Tick"/> or an
    /// input dispatch (<see cref="PushInput"/>, which runs outside the tick) the change waits: for the next time that timers would run, before them. So a click never despawns the
    /// scene, or spawns the next one, while the UI is still dispatching that click. Only the last change of a frame counts. When the scene is replaced in turn, they are despawned with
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

        DropPendingEntityScene();
        _pendingEntityScene = scene;
    }

    private void ChangeSceneNow(EntityScene scene)
    {
        DropPendingEntityScene();
        DespawnEntityScene();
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
        World.Streaming.DespawnOrphans();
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
        if (scene is { ReferenceCount: > 0 })
            scene.Release();
    }
}

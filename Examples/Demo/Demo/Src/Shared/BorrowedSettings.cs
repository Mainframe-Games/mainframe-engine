using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>
/// Settings of the whole engine, such as the volume of a bus, that the controls of one scene change. They are put back when it is left, so that no scene changes how the
/// next one looks or sounds.
/// </summary>
public sealed partial class BorrowedSettings
{
    private readonly List<Setting> _settings = [];
    private SceneEntities? _scene;

    public static void AddTo(SceneTree tree)
    {
        tree.World.SetResource(new BorrowedSettings());
        AddSystems(tree.Schedules);
    }

    /// <summary>To change some for <paramref name="scene"/>. What the scene before it changed is back.</summary>
    public BorrowedSettings For(SceneEntities scene)
    {
        if (ReferenceEquals(_scene, scene))
            return this;
        foreach (var setting in _settings)
            setting.PutBack();
        _settings.Clear();
        _scene = scene;
        return this;
    }

    /// <summary>Changes a setting of <paramref name="on"/> until the scene is left.</summary>
    /// <param name="on">What has the setting.</param>
    /// <param name="read">Reads it. Has to be a <c>static</c> lambda, as <paramref name="write"/>, by which the setting is known.</param>
    /// <param name="write">Sets it.</param>
    /// <param name="value">What to.</param>
    public void Set<TOn, T>(TOn on, Func<TOn, T> read, Action<TOn, T> write, T value)
        where TOn : class
    {
        var known = false;
        foreach (var setting in _settings)
            known |= setting.Is(on, write);
        if (!known)
            _settings.Add(new Setting<TOn, T>(on, write, read(on)));
        write(on, value);
    }

    [System]
    private static void PutBack(ResMut<BorrowedSettings> settings, Res<SceneEntities> scene) => settings.Value.For(scene.Value);

    private abstract class Setting
    {
        public abstract bool Is(object on, Delegate write);

        public abstract void PutBack();
    }

    private sealed class Setting<TOn, T>(TOn on, Action<TOn, T> write, T before) : Setting
        where TOn : class
    {
        public override bool Is(object other, Delegate otherWrite) => ReferenceEquals(on, other) && ReferenceEquals(write, otherWrite);

        public override void PutBack() => write(on, before);
    }
}

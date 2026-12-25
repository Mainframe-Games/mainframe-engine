using MainframeEngine.Ecs;
using MainframeEngine.Serialization;
using MainframeEngine.Upgrade;

namespace MainframeEngine.RenderTests.Host;

/// <summary>The nodes of a running tree as those that <see cref="NodeSceneConverter"/> takes, for tests that compare nodes with the entities they become. It goes with the engine's nodes.</summary>
internal static class NodeTwins
{
    /// <summary>Turns a node, and all under it, into a scene of entities.</summary>
    public static EntityScene? Convert(Node root, out IReadOnlyList<string> problems) => NodeSceneConverter.Convert(Of(root), out problems);

    /// <summary>The same node, and all under it, as data.</summary>
    public static MainframeEngine.Upgrade.Node Of(Node node)
    {
        var known = TypeRegistry.GetNearest(node.GetType());
        if (known is null || NodeTypes.Get(known.Name) is not { } type)
            return new MainframeEngine.Upgrade.MissingNode { Name = node.Name, OriginalType = known?.Name ?? node.GetType().Name };
        var twin = (MainframeEngine.Upgrade.Node)type.CreateInstance();
        (twin.Name, twin.SceneFilePath) = (node.Name, node.SceneFilePath);
        foreach (var group in node.Groups)
        {
            if (group.Persistent)
                twin.AddToGroup(group.Name);
        }

        if (node is DayNightCycle cycle && twin is MainframeEngine.Upgrade.DayNightCycle day) // which makes its lights itself
        {
            Copy(cycle.Sun, day.Sun);
            Copy(cycle.Moon, day.Moon);
        }
        else
        {
            foreach (var child in node.Children)
                twin.AddChild(Of(child));
        }

        Copy(node, twin);
        return twin;
    }

    private static void Copy(Node from, MainframeEngine.Upgrade.Node to)
    {
        var type = NodeTypes.Of(to);
        foreach (var property in TypeRegistry.GetNearest(from.GetType())!.Properties)
            type.FindProperty(property.Name)!.SetValue(to, property.GetValue(from));

        // What a file does not have: a rotation that was not set in degrees, and that a sprite plays already.
        if (from is Node3D place && to is MainframeEngine.Upgrade.Node3D placed)
            placed.Rotation = place.Rotation;
        if (from is AnimatedSprite2D sprite && sprite.IsPlaying() && to is MainframeEngine.Upgrade.AnimatedSprite2D playing)
            (playing.Autoplay, playing.SpeedScale) = (sprite.Animation, sprite.GetPlayingSpeed());
    }
}

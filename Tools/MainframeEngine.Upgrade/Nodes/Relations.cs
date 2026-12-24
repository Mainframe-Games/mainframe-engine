using System.Numerics;
using MainframeEngine.Serialization;

#pragma warning disable CS1591 // As in Nodes.cs.

namespace MainframeEngine.Upgrade;

// What the converter asks of nodes besides their properties: the nodes they are with, and what the engine worked out from the properties.

public abstract partial class CanvasItem
{
    /// <summary>What it takes its colour, its order and its look from; null for one that has the canvas above it.</summary>
    internal CanvasItem? CanvasParent => TopLevel ? null : Parent as CanvasItem;
}

public sealed partial class CanvasLayer
{
    internal float Rotation => float.DegreesToRadians(RotationDegrees);

    internal Transform2D Transform => Transform2D.FromTrs(Offset, Rotation, Scale);
}

public sealed partial class Sprite2D
{
    /// <summary>The part of the texture that <see cref="Frame"/> shows, in pixels. Only with a <see cref="Texture"/>.</summary>
    internal Rect2 SourceRect
    {
        get
        {
            var all = RegionEnabled ? RegionRect : new Rect2(0, 0, Texture!.Width, Texture.Height);
            var size = all.Size / new Vector2(Hframes, Vframes);
            return new Rect2(all.Position + new Vector2(Frame % Hframes, Frame / Hframes) * size, size);
        }
    }
}

public sealed partial class Label2D
{
    /// <summary>The box that its text is aligned in: <see cref="Width"/> by <see cref="Height"/>, each at least the text's.</summary>
    internal Vector2 Size
    {
        get
        {
            if (Font is not { } font)
                return new Vector2(Width, Height);
            var lines = new List<string>();
            if (Text.Length > 0)
                TextLayout.BreakLines(font, Text, FontSize, Width, Autowrap, lines);
            var width = lines.Aggregate(0f, (most, line) => MathF.Max(most, MathF.Ceiling(font.GetStringSize(line, fontSize: FontSize).X)));
            var height = lines.Count == 0 ? 0f : lines.Count * font.GetHeight(FontSize) + (lines.Count - 1) * LineSpacing;
            return new Vector2(MathF.Max(Width, width), MathF.Max(Height, height));
        }
    }
}

public sealed partial class Skeleton2D
{
    /// <summary>Its bones, each before those under it.</summary>
    internal List<Bone2D> Bones
    {
        get
        {
            var bones = new List<Bone2D>();
            Collect(this);
            return bones;

            void Collect(Node under)
            {
                foreach (var bone in under.Children.OfType<Bone2D>())
                {
                    bones.Add(bone);
                    Collect(bone);
                }
            }
        }
    }
}

public sealed partial class Bone2D
{
    internal Transform2D SkeletonRest => Parent is Bone2D above ? above.SkeletonRest * Rest : Rest;
}

/// <summary>A <c>TileMapLayer</c> of a 1.x scene: the <see cref="TileMap"/> that it was, and its place among nodes.</summary>
public sealed partial class TileMapLayer : Node2D
{
    /// <summary>The tiles, which its properties are of.</summary>
    public TileMap Map { get; } = new();

    [Export] public bool Enabled { get; set; } = true;

    [Export]
    public TileSet? TileSet
    {
        get => Map.TileSet;
        set => Map.TileSet = value;
    }

    [Export]
    public int YSortOrigin
    {
        get => Map.YSortOrigin;
        set => Map.YSortOrigin = value;
    }

    [Export]
    public bool XDrawOrderReversed
    {
        get => Map.XDrawOrderReversed;
        set => Map.XDrawOrderReversed = value;
    }

    [Export]
    public int RenderingQuadrantSize
    {
        get => Map.RenderingQuadrantSize;
        set => Map.RenderingQuadrantSize = value;
    }

    [Export] public bool CollisionEnabled { get; set; } = true;

    [Export] public DebugVisibilityMode CollisionVisibilityMode { get; set; }

    [Export]
    public string[] TileMapData
    {
        get => Map.TileMapData;
        set => Map.TileMapData = value;
    }
}

public sealed partial class MeshInstance3D
{
    /// <summary>The skeleton that its mesh bends with.</summary>
    internal Skeleton3D? Bones => Mesh is { IsSkinned: true } && !Skeleton.IsEmpty ? GetNodeOrNull<Skeleton3D>(Skeleton) : null;
}

public sealed partial class PhysicalBoneSimulator3D
{
    internal Skeleton3D? Skeleton => Parent as Skeleton3D;
}

public sealed partial class PhysicalBone3D
{
    internal PhysicalBoneSimulator3D? Simulator => Parent as PhysicalBoneSimulator3D;
}

public sealed partial class ProceduralLocomotion3D
{
    /// <summary>Which of the nodes under <paramref name="root"/> is which joint of a body: those that its properties name, and the others by their names and places.</summary>
    internal HumanoidMap? JointMap(Node3D root, out string? problem)
    {
        var known = new Dictionary<string, string>();
        foreach (var (bone, path) in new (HumanoidBone, NodePath)[]
        {
            (HumanoidBone.Hips, Hips), (HumanoidBone.Spine, Spine), (HumanoidBone.Chest, Chest), (HumanoidBone.Head, Head),
            (HumanoidBone.LeftUpperLeg, LeftUpperLeg), (HumanoidBone.LeftLowerLeg, LeftLowerLeg), (HumanoidBone.LeftFoot, LeftFoot),
            (HumanoidBone.RightUpperLeg, RightUpperLeg), (HumanoidBone.RightLowerLeg, RightLowerLeg), (HumanoidBone.RightFoot, RightFoot),
            (HumanoidBone.LeftUpperArm, LeftUpperArm), (HumanoidBone.LeftLowerArm, LeftLowerArm),
            (HumanoidBone.RightUpperArm, RightUpperArm), (HumanoidBone.RightLowerArm, RightLowerArm),
        })
        {
            if (path.IsEmpty)
                continue;
            if (GetNodeOrNull<Node3D>(path) is not { } joint)
            {
                problem = $"no joint node at '{path}' ({bone}).";
                return null;
            }

            known[bone.ToString()] = root.GetPathTo(joint).ToString();
        }

        var joints = new List<HumanoidDetector.Joint>();
        Walk(root, -1, Transform3D.Identity);
        problem = null;
        return HumanoidDetector.Detect(joints, known, out _);

        // Only plain places are joints; meshes, bodies, lights and cameras hang on them.
        void Walk(Node3D above, int parent, Transform3D place)
        {
            foreach (var joint in above.Children.OfType<Node3D>().Where(static child => child.GetType() == typeof(Node3D)))
            {
                var at = place * joint.Transform;
                joints.Add(new HumanoidDetector.Joint(root.GetPathTo(joint).ToString(), joint.Name, parent, at.Origin));
                Walk(joint, joints.Count - 1, at);
            }
        }
    }
}

public sealed partial class DayNightCycle
{
    /// <summary>With the two lights that it always has, which a scene does not say.</summary>
    public DayNightCycle()
    {
        AddChild(Sun);
        AddChild(Moon);
    }

    /// <summary>The light of the sun.</summary>
    public DirectionalLight3D Sun { get; } = new() { Name = "Sun" };

    /// <summary>The light of the moon.</summary>
    public DirectionalLight3D Moon { get; } = new() { Name = "Moon", Energy = 0f, CastsShadows = false };
}

public sealed partial class LightProbeVolume
{
    /// <summary>The day that it follows: the one that it names, or the first of the scene.</summary>
    internal DayNightCycle? Cycle
    {
        get
        {
            if (!DayNightCycle.IsEmpty)
                return GetNodeOrNull<DayNightCycle>(DayNightCycle);
            Node top = this;
            while (top.Parent is { } above)
                top = above;
            return First(top);

            static DayNightCycle? First(Node node) => node as DayNightCycle ?? node.Children.Select(First).FirstOrDefault(static found => found is not null);
        }
    }
}

public sealed partial class OmniLight3D
{
    // Those of version 1 cast shadows unless they said otherwise.
    [SerializedMigration(1)]
    internal static void KeepShadows(PropertyBag properties)
    {
        if (!properties.Contains(nameof(CastsShadows)))
            properties.SetBoolean(nameof(CastsShadows), true);
    }
}

public sealed partial class SpotLight3D
{
    [SerializedMigration(1)]
    internal static void KeepShadows(PropertyBag properties) => OmniLight3D.KeepShadows(properties);
}

public sealed partial class WorldEnvironment
{
    // Version 1 had the look itself, not in a profile.
    [SerializedMigration(1)]
    internal static void MovePostProcess(PropertyBag properties)
    {
        PropertyBag? moved = null;
        foreach (var name in PostProcessProfile.MovedPropertyNames)
        {
            if (!properties.TryGet(name, out var value))
                continue;
            (moved ??= new PropertyBag()).Set(name, value);
            properties.Remove(name);
        }

        if (moved is not null && !properties.Contains(nameof(PostProcess)))
            properties.SetInlineResource(nameof(PostProcess), nameof(PostProcessProfile), moved);
    }

    /// <summary>What it says, as the settings of a scene of entities, which have the same names.</summary>
    internal SceneEnvironment Settings
    {
        get
        {
            var settings = new SceneEnvironment();
            var properties = TypeRegistry.GetRequired(typeof(SceneEnvironment));
            foreach (var mine in NodeTypes.Of(this).Properties)
                properties.FindProperty(mine.Name)?.SetValue(settings, mine.GetValue(this)); // those of any node have no counterpart
            return settings;
        }
    }
}

// Defaults that are not those of the type they derive from.

public abstract partial class GeometryInstance3D
{
    protected GeometryInstance3D() => CastShadows = true;
}

public sealed partial class SpineNode
{
    public SpineNode() => CastShadows = true;
}

public sealed partial class Grid3D
{
    public Grid3D() => RenderPriority = -100;
}

public sealed partial class OmniLight3D
{
    public OmniLight3D() => (CastsShadows, ShadowResolution) = (false, 512);
}

public sealed partial class SpotLight3D
{
    public SpotLight3D() => (CastsShadows, ShadowResolution) = (false, 1024);
}

public sealed partial class ProceduralLocomotion3D
{
    public ProceduralLocomotion3D() => ProcessPriority = 900;
}

public sealed partial class TwoBoneIk3D
{
    public TwoBoneIk3D() => ProcessPriority = 900;
}

public sealed partial class PhysicalBoneSimulator3D
{
    public PhysicalBoneSimulator3D() => ProcessPriority = 1000;
}

public sealed partial class Ragdoll3D
{
    public Ragdoll3D() => ProcessPriority = 1000;
}

public sealed partial class UiMarkerHost
{
    public UiMarkerHost() => Source = "Assets/UI/markers/markers.rml";
}

public sealed partial class InputRebinder
{
    public InputRebinder() => ProcessMode = ProcessMode.Always;
}

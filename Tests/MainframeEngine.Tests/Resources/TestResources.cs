using System.Drawing;
using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Resources;

using Color = System.Drawing.Color;

// They are internal (not private nested) so the source generator registers them, exactly like a game's types.

/// <summary>One exported member of every kind that a resource can have.</summary>
internal sealed class AllTypesResource : Resource
{
    [Export] public bool Flag { get; set; }
    [Export] public byte Byte { get; set; }
    [Export] public int Int { get; set; } = 7;
    [Export] public long Long { get; set; }
    [Export] public uint UInt { get; set; }
    [Export] public ulong ULong { get; set; }
    [Export] public short Short { get; set; }
    [Export(Range = "0,10,0.5")] public float Float { get; set; } = 1.5f;
    [Export] public double Double { get; set; }
    [Export(Multiline = true)] public string Text { get; set; } = "default";
    [Export] public string? NullableText { get; set; }
    [Export] public TestMode Mode { get; set; }
    [Export(Flags = true)] public TestFlags Flags { get; set; }
    [Export] public Vector2 Vec2 { get; set; }
    [Export] public Vector4 Vec4 { get; set; }
    [Export] public Quaternion Quat { get; set; } = Quaternion.Identity;
    [Export] public Color Tint { get; set; } = Color.White;
    [Export] public Transform3D Xform { get; set; } = Transform3D.Identity;
    [Export] public Transform2D Xform2D { get; set; } = Transform2D.Identity;
    [Export] public float[]? Weights { get; set; }
    [Export] public List<string>? Tags { get; set; }
    [Export] public TestResource? Data { get; set; }
    [Export] public List<TestResource>? DataList { get; set; }

    [ExportGroup("Fields")]
    [Export] public int Field = 3;
}

/// <summary>Version 3 of a type whose "Speed" was "Velocity" in v1 and a scalar "Size" became a vector in v2.</summary>
[SerializedVersion(3)]
internal sealed class MigratedResource : Resource
{
    [Export] public float Speed { get; set; }
    [Export] public Vector3 Size { get; set; } = Vector3.One;

    [SerializedMigration(1)]
    internal static void From1(PropertyBag properties) => properties.Rename("Velocity", "Speed");

    [SerializedMigration(2)]
    internal static void From2(PropertyBag properties)
    {
        if (properties.TryGet("Size", out var size) && size.ValueKind == System.Text.Json.JsonValueKind.Number)
        {
            var s = size.GetSingle();
            properties.SetNumbers("Size", s, s, s);
        }
    }
}

/// <summary>An entity that holds a resource.</summary>
[Component]
internal struct HoldsResource(ResourceHandle<TestResource> data)
{
    public ResourceHandle<TestResource> Data = data;
}

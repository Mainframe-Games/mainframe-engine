using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;
using DrawingColor = System.Drawing.Color;

namespace MainframeEngine.DevTools;

/// <summary>A place that holds a value a developer can change: a component of an entity, a field in one, a property of a resource.</summary>
internal abstract class Slot(string name, Type type)
{
    public string Name { get; } = name;

    public Type Type { get; } = type;

    /// <summary>The least and most of a number, from <see cref="ExportAttribute.Range"/>.</summary>
    public (double Min, double Max)? Range { get; init; }

    /// <summary>The smallest thing around it that a file can hold: a whole field of a component, or a property of a resource. Changes are noted for that.</summary>
    public virtual Slot Whole => this;

    /// <summary>False once its entity or component is gone.</summary>
    public abstract bool Exists { get; }

    public abstract object? Get();

    public abstract void Set(object? value);

    protected static (double Min, double Max)? RangeOf(string? range) =>
        new ExportHints { Range = range }.TryGetRange(out var min, out var max, out _) ? (min, max) : null;
}

/// <summary>A component that scene files can hold.</summary>
internal sealed class ComponentSlot(World world, Entity entity, ComponentSchema schema) : Slot(schema.Name, schema.Type)
{
    public World World => world;

    public Entity Entity => entity;

    public ComponentSchema Schema => schema;

    public override bool Exists => world.IsAlive(entity) && world.Has(entity, schema.Component);

    public override object Get() => schema.Box(world, entity);

    public override void Set(object? value) => schema.Unbox(world, entity, value);
}

/// <summary>A field of a struct in another slot.</summary>
internal sealed class FieldSlot(Slot parent, FieldInfo field) : Slot(field.Name, field.FieldType)
{
    public Slot Parent => parent;

    public override Slot Whole => parent is ComponentSlot ? this : parent.Whole;

    public override bool Exists => parent.Exists;

    public override object? Get() => field.GetValue(parent.Get());

    public override void Set(object? value)
    {
        var whole = parent.Get(); // a copy, with what the game has changed meanwhile
        field.SetValue(whole, value);
        parent.Set(whole);
    }

    public static IEnumerable<FieldSlot> Of(Slot parent) =>
        FieldsOf(parent.Type).Select(field => new FieldSlot(parent, field) { Range = RangeOf(field.GetCustomAttribute<ExportAttribute>()?.Range) });

    /// <summary>The fields of a struct that scene files hold.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Only in Debug builds, which are not trimmed.")]
    public static IEnumerable<FieldInfo> FieldsOf(Type type) => type.GetFields(BindingFlags.Instance | BindingFlags.Public).Where(static field => !field.IsInitOnly);
}

/// <summary>An exported property of a resource, which others may use too.</summary>
internal sealed class PropertySlot(Resource resource, ExportPropertyInfo property) : Slot(property.Name, property.ValueType)
{
    public Resource Resource => resource;

    public ExportPropertyInfo Property => property;

    public override bool Exists => true;

    public override object? Get() => property.GetValue(resource);

    public override void Set(object? value) => property.SetValue(resource, value);

    public static IEnumerable<PropertySlot> Of(Resource resource) => TypeRegistry.Get(resource.GetType()) is { } info
        ? info.Properties.Where(static property => !property.Hints.Storage).Select(property => new PropertySlot(resource, property) { Range = RangeOf(property.Hints.Range) })
        : [];
}

/// <summary>One of the resources in a list. It opens to its properties; another cannot be put in its place.</summary>
internal sealed class ItemSlot(Slot list, int index) : Slot($"{list.Name}[{index}]", typeof(Resource))
{
    public override Slot Whole => list.Whole;

    public override bool Exists => list.Exists && list.Get() is System.Collections.IList items && index < items.Count;

    public override object? Get() => ((System.Collections.IList)list.Get()!)[index];

    public override void Set(object? value) => throw new NotSupportedException("a list is not changed here");
}

/// <summary>The material that a mesh is drawn with: that of the entity, or else that of the mesh. Setting it gives the entity one.</summary>
internal sealed class MaterialSlot(World world, Entity entity) : Slot(nameof(MeshInstance.Material), typeof(ResourceHandle<Material>))
{
    public World World => world;

    public Entity Entity => entity;

    public override bool Exists => world.IsAlive(entity) && world.Has<MeshInstance>(entity);

    /// <summary>The entity has one of its own, and does not use the mesh's.</summary>
    public bool IsOwn => world.Read<MeshInstance>(entity).Material.Value is not null;

    public override object Get() => Of(world.Read<MeshInstance>(entity)) is { } material ? ResourceHandle.Of(material) : default(ResourceHandle<Material>);

    // Undone, it has none again, and shows that of the mesh.
    public override void Set(object? value)
    {
        ref var mesh = ref world.Get<MeshInstance>(entity);
        var material = (ResourceHandle<Material>)value!;
        mesh.Material = material.Value is { } it && ReferenceEquals(it, OfMesh(mesh)) ? default : material;
    }

    /// <summary>A value that means the material of the mesh.</summary>
    public bool IsOfMesh(object? value) => value is ResourceHandle<Material> { Value: { } it } && Exists && ReferenceEquals(it, OfMesh(world.Read<MeshInstance>(entity)));

    /// <summary>How many entities are drawn with a material.</summary>
    public static int CountUsers(World world, Material material)
    {
        var count = 0;
        foreach (var chunk in world.Query<MeshInstance>())
        {
            foreach (ref readonly var mesh in chunk.ReadColumn<MeshInstance>())
            {
                if (ReferenceEquals(Of(mesh), material))
                    count++;
            }
        }

        return count;
    }

    private static Material? Of(in MeshInstance mesh) => mesh.Material.Value ?? OfMesh(mesh);

    // With more than one surface there is no "the" material.
    private static Material? OfMesh(in MeshInstance mesh) => mesh.Mesh.Value is { SurfaceCount: 1 } it ? it.GetSurfaceMaterial(0) : null;
}

/// <summary>A colour as its hue, saturation, value or hex digits.</summary>
internal sealed class ColorSlot(Slot color, ColorSlot.Part part, ColorSlot.Picked picked) : Slot(part.ToString(), part == Part.Hex ? typeof(string) : typeof(float))
{
    public enum Part
    {
        Hue,
        Saturation,
        Value,
        Hex,
    }

    /// <summary>Hue and saturation while the colour is one that has none, so that a slider does not jump on its way over black or grey.</summary>
    public sealed class Picked
    {
        public Vector3 Hsv { get; set; }
    }

    public override Slot Whole => color.Whole;

    public override bool Exists => color.Exists;

    public override object Get()
    {
        var rgba = Colors.Get(color.Get()!);
        if (part == Part.Hex)
            return Colors.ToHex(rgba);
        var hsv = Current(rgba);
        return part switch { Part.Hue => hsv.X, Part.Saturation => hsv.Y, _ => hsv.Z };
    }

    public override void Set(object? value)
    {
        var old = color.Get()!;
        var rgba = Colors.Get(old);
        if (part == Part.Hex)
        {
            color.Set(Colors.With(old, Colors.FromHex((string)value!, rgba.W)));
            return;
        }

        var hsv = Current(rgba);
        var number = Convert.ToSingle(value, CultureInfo.InvariantCulture);
        picked.Hsv = part switch { Part.Hue => hsv with { X = number }, Part.Saturation => hsv with { Y = number }, _ => hsv with { Z = number } };
        color.Set(Colors.With(old, new Vector4(Colors.FromHsv(picked.Hsv), rgba.W)));
    }

    private Vector3 Current(Vector4 rgba)
    {
        var rgb = rgba.AsVector3();
        if (Vector3.Distance(Colors.FromHsv(picked.Hsv), rgb) > 0.006f) // more than what a byte rounds
            picked.Hsv = Colors.ToHsv(rgb);
        return picked.Hsv;
    }
}

/// <summary>Colours in the types that components and resources have them in.</summary>
internal static class Colors
{
    /// <summary>A vector is a colour when it is called one.</summary>
    public static bool Is(Slot slot) =>
        slot.Type == typeof(Color) || slot.Type == typeof(DrawingColor)
        || ((slot.Type == typeof(Vector3) || slot.Type == typeof(Vector4)) && slot.Name.EndsWith("Color", StringComparison.Ordinal));

    public static Vector4 Get(object color) => color switch
    {
        Color it => new Vector4(it.R, it.G, it.B, it.A),
        DrawingColor it => new Vector4(it.R, it.G, it.B, it.A) / 255f,
        Vector3 it => new Vector4(it, 1f),
        _ => (Vector4)color,
    };

    /// <summary>A colour of the same type as <paramref name="like"/>.</summary>
    public static object With(object like, Vector4 rgba) => like switch
    {
        Color => new Color(rgba.X, rgba.Y, rgba.Z, rgba.W),
        DrawingColor => DrawingColor.FromArgb(Byte(rgba.W), Byte(rgba.X), Byte(rgba.Y), Byte(rgba.Z)),
        Vector3 => rgba.AsVector3(),
        _ => rgba,
    };

    public static string ToHex(Vector4 rgba) => $"#{Byte(rgba.X):x2}{Byte(rgba.Y):x2}{Byte(rgba.Z):x2}";

    /// <summary>"#ffaa50", with how opaque it is when it is not quite; numbers for a light that is brighter than white.</summary>
    public static string Show(object color)
    {
        var rgba = Get(color);
        var rgb = MathF.Max(rgba.X, MathF.Max(rgba.Y, rgba.Z)) > 1f ? string.Create(CultureInfo.InvariantCulture, $"{rgba.X:0.##}, {rgba.Y:0.##}, {rgba.Z:0.##}") : ToHex(rgba);
        return rgba.W == 1f ? rgb : string.Create(CultureInfo.InvariantCulture, $"{rgb} {rgba.W * 100f:0}%");
    }

    public static Vector4 FromHex(string text, float alpha)
    {
        var digits = text.Trim().TrimStart('#');
        if (digits.Length != 6 || !int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
            throw new FormatException($"'{text}' is not a colour, as #ff8800.");
        return new Vector4((rgb >> 16) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, alpha);
    }

    /// <summary>Hue in degrees, saturation and value from 0 to 1 (a value beyond that is a brighter light).</summary>
    public static Vector3 ToHsv(Vector3 rgb)
    {
        var most = MathF.Max(rgb.X, MathF.Max(rgb.Y, rgb.Z));
        var span = most - MathF.Min(rgb.X, MathF.Min(rgb.Y, rgb.Z));
        if (span <= 0f || most <= 0f)
            return new Vector3(0f, 0f, most);
        var hue = most == rgb.X ? (rgb.Y - rgb.Z) / span : most == rgb.Y ? 2f + ((rgb.Z - rgb.X) / span) : 4f + ((rgb.X - rgb.Y) / span);
        return new Vector3(((hue * 60f) + 360f) % 360f, span / most, most);
    }

    public static Vector3 FromHsv(Vector3 hsv)
    {
        return new Vector3(Channel(5f), Channel(3f), Channel(1f));

        float Channel(float n)
        {
            var k = (n + (hsv.X / 60f)) % 6f;
            return hsv.Z - (hsv.Z * hsv.Y * Math.Clamp(MathF.Min(k, 4f - k), 0f, 1f));
        }
    }

    private static int Byte(float value) => (int)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f);
}

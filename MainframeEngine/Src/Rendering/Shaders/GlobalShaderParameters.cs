using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>
/// The values of the global shader parameters (Godot's <c>global uniform</c>, ADR 0308), by name: what every spatial
/// shader's <c>struct Globals</c> field of that name reads. <see cref="RenderServer"/> owns one; the mesh renderer writes
/// each shader's globals block from it (<see cref="Write"/>) when <see cref="Version"/> moves. Values are kept as up to
/// four floats (an int or bool as its value), so setting one that exists allocates nothing.
/// </summary>
internal sealed class GlobalShaderParameters
{
    private readonly Dictionary<string, Vector4> _values = new(StringComparer.Ordinal);

    /// <summary>Changes whenever a value is set to something new or removed.</summary>
    public int Version { get; private set; }

    /// <summary>The names with a value, for tools.</summary>
    public IEnumerable<string> Names => _values.Keys;

    /// <summary>Sets <paramref name="name"/> to <paramref name="value"/> (components a field does not have are ignored).</summary>
    public void Set(string name, Vector4 value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        RenderLane.Join();
        ref var slot = ref CollectionsMarshal.GetValueRefOrAddDefault(_values, name, out var exists);
        if (exists && slot == value)
            return;
        slot = value;
        Version++;
    }

    public bool TryGet(string name, out Vector4 value) => _values.TryGetValue(name, out value);

    /// <summary>Removes <paramref name="name"/>'s value: shaders read their own default (or 0) again.</summary>
    public bool Remove(string name)
    {
        RenderLane.Join();
        if (!_values.Remove(name))
            return false;
        Version++;
        return true;
    }

    /// <summary>
    /// The std140 bytes of a shader's globals block: each field's value by name, else its literal default, else 0;
    /// <c>[color]</c> vectors converted from sRGB to linear, as a spatial material's.
    /// </summary>
    public void Write(IReadOnlyList<ShaderUniform> globals, Span<byte> block)
    {
        block.Clear();
        Span<float> values = stackalloc float[4];
        for (var i = 0; i < globals.Count; i++) // no enumerator: 0 B when a value moves every frame
        {
            var u = globals[i];
            var target = block.Slice(u.Offset, u.Size);
            var components = ShaderUniform.Components(u.Type);
            if (_values.TryGetValue(u.Name, out var v))
            {
                values[0] = v.X;
                values[1] = v.Y;
                values[2] = v.Z;
                values[3] = v.W;
                ShaderValues.Store(target, values[..Math.Min(components, 4)], ShaderValues.IsInteger(u.Type));
            }
            else if (u.Default is { } d)
            {
                ShaderValues.Store(target, d, ShaderValues.IsInteger(u.Type));
            }
            else
            {
                continue;
            }

            if (u.SourceColor && u.Type is ShaderUniformType.Vec3 or ShaderUniformType.Vec4)
                ShaderValues.Linearize(target, 1, u.Size);
        }
    }
}

using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A <see cref="ParticleProcessMaterial"/>'s curves baked into 256-entry tables, which both simulation targets read
/// (ADR 0303; Godot bakes its <c>CurveTexture</c> and <c>GradientTexture1D</c> at 256): entry <c>i</c> is the resource
/// sampled at <c>i / 255</c>, read with linear interpolation between entries. <see cref="Curve"/> and
/// <see cref="Gradient"/> have no change tracking (their arrays can be edited in place), so <see cref="Refresh"/>
/// rebuilds a table when its resource's content hash changes. Allocates only when a table is first built.
/// </summary>
internal sealed class ParticleCurveTables
{
    public const int Size = 256;

    private readonly Table<float> _scale = new();
    private readonly Table<Vector4> _ramp = new();
    private readonly Table<Vector4> _initial = new();

    /// <summary>The baked <see cref="ParticleProcessMaterial.ScaleCurve"/>, or null without one.</summary>
    public float[]? Scale => _scale.Values;

    /// <summary>The baked <see cref="ParticleProcessMaterial.ColorRamp"/> (straight sRGB), or null without one.</summary>
    public Vector4[]? ColorRamp => _ramp.Values;

    /// <summary>The baked <see cref="ParticleProcessMaterial.ColorInitialRamp"/> (straight sRGB), or null without one.</summary>
    public Vector4[]? ColorInitialRamp => _initial.Values;

    /// <summary>Changes on every rebuild or removal of a table (the GPU target re-uploads them then).</summary>
    public int Version { get; private set; }

    /// <summary>Rebuilds the tables whose resource changed (or was replaced) since the last call.</summary>
    public void Refresh(ParticleProcessMaterial? material)
    {
        var scale = material?.ScaleCurve;
        var changed = _scale.NeedsBuild(scale, scale is null ? 0 : Hash(scale), out var cleared);
        if (changed)
            for (var i = 0; i < Size; i++)
                _scale.Values![i] = scale!.Sample(i / (Size - 1f));
        changed |= cleared;
        changed |= Bake(_ramp, material?.ColorRamp);
        changed |= Bake(_initial, material?.ColorInitialRamp);
        if (changed)
            Version++;
    }

    /// <summary>The scale curve at <paramref name="t"/> (0..1); 1 without one.</summary>
    public float SampleScale(float t) => Scale is { } table ? Lerp(table, t) : 1f;

    /// <summary>The colour ramp at <paramref name="t"/> (0..1); white without one.</summary>
    public Vector4 SampleColorRamp(float t) => ColorRamp is { } table ? Lerp(table, t) : Vector4.One;

    /// <summary>The initial colour ramp at <paramref name="t"/> (0..1); white without one.</summary>
    public Vector4 SampleColorInitialRamp(float t) => ColorInitialRamp is { } table ? Lerp(table, t) : Vector4.One;

    // True when the table changed (rebuilt or cleared).
    private static bool Bake(Table<Vector4> table, Gradient? gradient)
    {
        var built = table.NeedsBuild(gradient, gradient is null ? 0 : Hash(gradient), out var cleared);
        if (built)
            for (var i = 0; i < Size; i++)
                table.Values![i] = gradient!.Sample(i / (Size - 1f));
        return built || cleared;
    }

    private static float Lerp(float[] table, float t)
    {
        var x = Math.Clamp(t, 0f, 1f) * (Size - 1);
        var i = Math.Min((int)x, Size - 2);
        return table[i] + (table[i + 1] - table[i]) * (x - i);
    }

    private static Vector4 Lerp(Vector4[] table, float t)
    {
        var x = Math.Clamp(t, 0f, 1f) * (Size - 1);
        var i = Math.Min((int)x, Size - 2);
        return Vector4.Lerp(table[i], table[i + 1], x - i);
    }

    private static int Hash(Curve c)
    {
        var h = new HashCode();
        foreach (var o in c.Offsets)
            h.Add(o);
        foreach (var v in c.Values)
            h.Add(v);
        h.Add(c.Offsets.Length);
        return h.ToHashCode();
    }

    private static int Hash(Gradient g)
    {
        var h = new HashCode();
        foreach (var o in g.Offsets)
            h.Add(o);
        foreach (var c in g.Colors)
            h.Add(c);
        h.Add(g.Offsets.Length);
        h.Add(g.InterpolationMode);
        return h.ToHashCode();
    }

    private sealed class Table<T>
    {
        private object? _source;
        private int _hash;
        private T[]? _storage;

        public T[]? Values { get; private set; }

        // True when the caller must fill Values: the source or its content changed. A null source clears the table
        // (`cleared`: it had one).
        public bool NeedsBuild(object? source, int hash, out bool cleared)
        {
            cleared = false;
            if (ReferenceEquals(source, _source) && hash == _hash && (source is null) == (Values is null))
                return false;
            cleared = source is null && Values is not null;
            _source = source;
            _hash = hash;
            Values = source is null ? null : _storage ??= new T[Size];
            return source is not null;
        }
    }
}

using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>
/// The clustered light list of one view (ADR 0306, <c>include/light_clusters.slang</c>): the unshadowed point and spot
/// lights (<see cref="LightEnvironment.IsClustered"/>) binned on the CPU into a froxel grid of
/// <see cref="ShaderLimits.ClusterGridX"/> × <see cref="ShaderLimits.ClusterGridY"/> × <see cref="ShaderLimits.ClusterGridZ"/>
/// clusters: x and y split the view's NDC evenly, z splits view depth logarithmically between the near and far planes
/// (Doom 2016's grid; Persson's per-slice sphere bounds). Each frame slot and view has one storage buffer of
/// <see cref="BufferSize"/> bytes at set 0 binding 11 that <see cref="Build"/> fills: a header, the lights, a record
/// (offset + count) per cluster and one list of 16-bit light indices. Allocation-free.
/// </summary>
/// <remarks>
/// Buffer layout (bytes): 0 the view-projection (16 floats, the C# row-major layout: clip = x row0 + y row1 + z row2 +
/// row3), 64 the depth row (view depth = dot(world, 1)), 80 (log-slice scale, log-slice bias, 0, 0), 96 (light count,
/// 0, 0, 0) as uints; <see cref="LightsOffset"/> the lights, 64 bytes each in the <c>SpotLight</c> layout of
/// <c>lights_data.slang</c> (<c>outerPad.y</c> = 1 for a spot light, 0 for a point light); <see cref="RecordsOffset"/> one
/// uint per cluster, offset into the index list | count &lt;&lt; 20, cluster (x, y, z) at (z · Y + y) · X + x;
/// <see cref="ItemsOffset"/> the indices, two per uint (low half first).
/// </remarks>
/// <param name="jobs">The workers that work out which clusters each light reaches; the engine's when null.</param>
internal sealed class LightClusters(JobScheduler? jobs = null) : IJobChunk
{
    public const int GridX = ShaderLimits.ClusterGridX;
    public const int GridY = ShaderLimits.ClusterGridY;
    public const int GridZ = ShaderLimits.ClusterGridZ;
    public const int ClusterCount = GridX * GridY * GridZ;
    public const int MaxLights = ShaderLimits.MaxClusteredLights;
    public const int MaxItems = ShaderLimits.MaxClusterItems;

    /// <summary>The header: the view-projection, the depth row, the slice parameters and the light count.</summary>
    public const int HeaderSize = 128;

    /// <summary>The header's light count (a uint): 0 for a view without clustered lights.</summary>
    public const int CountOffset = 96;

    public const int LightStride = 64;
    public const int LightsOffset = HeaderSize;
    public const int RecordsOffset = LightsOffset + MaxLights * LightStride;
    public const int ItemsOffset = RecordsOffset + ClusterCount * sizeof(uint);
    public const int BufferSize = ItemsOffset + MaxItems * sizeof(ushort);

    /// <summary>The count's bits in a cluster record; the offset takes the rest.</summary>
    public const int CountShift = 20;

    /// <summary>
    /// The depth the log slices end at when the far plane is further (or infinite): the last slice reaches to the far
    /// plane, so nothing is lost, only resolution in the distance.
    /// </summary>
    public const float MaxSliceDepth = 10_000f;

    // Per-slice screen bounds of one light (at most GridZ slices).
    [StructLayout(LayoutKind.Sequential)]
    private struct SliceRect
    {
        public int Z, X0, X1, Y0, Y1;
    }

    /// <summary>Lights a worker bins at a time (a few hundred nanoseconds each).</summary>
    private const int LightsPerJob = 64;

    private Light[] _lights = new Light[64]; // the clustered ones, in list order
    private SliceRect[] _rects = [];         // GridZ for each light
    private int[] _slices = [];              // how many of them each light has
    private int _lightCount;
    private readonly int[] _counts = new int[ClusterCount]; // lights per cluster, then (pass 2) each list's end
    private readonly int[] _cursors = new int[ClusterCount];
    private readonly ushort[] _items = new ushort[MaxItems];
    private bool _warnedLights;
    private bool _warnedItems;

    // The view of the current Build.
    private Matrix4x4 _view;
    private Matrix4x4 _projection;
    private Vector3 _origin;
    private float _near, _far, _sliceNear, _sliceScale, _sliceBias;

    /// <summary>True when <paramref name="lights"/> has a light the clusters would take (before view culling).</summary>
    public static bool HasCandidates(LightEnvironment lights)
    {
        ArgumentNullException.ThrowIfNull(lights);
        foreach (var light in lights.PointLights)
            if (LightEnvironment.IsClustered(light))
                return true;
        foreach (var light in lights.SpotLights)
            if (LightEnvironment.IsClustered(light))
                return true;
        return false;
    }

    /// <summary>The (log) depth slice of view depth <paramref name="depth"/>, as the shaders compute it.</summary>
    public int SliceOf(float depth) =>
        Math.Clamp((int)MathF.Floor(MathF.Log2(MathF.Max(depth, 1e-6f)) * _sliceScale + _sliceBias), 0, GridZ - 1);

    /// <summary>
    /// Bins the clustered lights of <paramref name="lights"/> seen through <paramref name="view"/> and
    /// <paramref name="projection"/> (the view's jittered projection, as its shaders rasterize) into
    /// <paramref name="destination"/> (at least <see cref="BufferSize"/> bytes, laid out as the remarks say). Lights in
    /// no cluster are skipped; past <see cref="MaxLights"/> visible lights or <see cref="MaxItems"/> list entries the rest
    /// are dropped (one warning each). <paramref name="view"/> takes positions relative to <paramref name="origin"/>
    /// (<see cref="RenderOrigin"/>), and the buffer has such positions. Returns the number of lights written.
    /// </summary>
    public int Build(LightEnvironment lights, in Matrix4x4 view, in Matrix4x4 projection, Span<byte> destination, Vector3 origin = default)
    {
        ArgumentNullException.ThrowIfNull(lights);
        _origin = origin;
        if (destination.Length < BufferSize)
            throw new ArgumentException($"Light clusters need {BufferSize} bytes.", nameof(destination));

        SetView(view, projection);
        Array.Clear(_counts);
        Bin(lights);

        // Pass 1: which lights reach a cluster (they get an index and their data), and how many lights each cluster has.
        var f = MemoryMarshal.Cast<byte, float>(destination[LightsOffset..RecordsOffset]);
        var count = CountLights(f);

        // Offsets: a prefix sum, each cluster clamped to what is left of the list.
        var records = MemoryMarshal.Cast<byte, uint>(destination[RecordsOffset..ItemsOffset]);
        var offset = 0;
        for (var c = 0; c < ClusterCount; c++)
        {
            var n = Math.Min(_counts[c], MaxItems - offset);
            if (n < _counts[c] && !_warnedItems)
            {
                _warnedItems = true;
                Log.Warning($"Light clusters: more than {MaxItems} cluster entries in one view; the rest are dropped (MAX_CLUSTER_ITEMS).");
            }

            _cursors[c] = offset;
            _counts[c] = offset + n; // from here on: one past the cluster's last entry
            records[c] = (uint)offset | ((uint)n << CountShift);
            offset += n;
        }

        // Pass 2: the index lists (the same lights in the same order as pass 1).
        WriteItems(count);
        Array.Clear(_lights, 0, _lightCount); // drop the references
        MemoryMarshal.AsBytes(_items.AsSpan(0, (offset + 1) & ~1)).CopyTo(destination[ItemsOffset..]);

        WriteHeader(destination, count);
        lights.ClusteredLightCount = count;
        return count;
    }

    /// <summary>Writes a header with no lights into <paramref name="destination"/>: the shaders skip the clusters.</summary>
    public static void WriteEmpty(Span<byte> destination) => destination.Slice(CountOffset, sizeof(uint)).Clear();

    private void SetView(in Matrix4x4 view, in Matrix4x4 projection)
    {
        _view = view;
        _projection = projection;
        (_near, _far) = ClipPlanes(projection);
        _sliceNear = MathF.Max(_near, 1e-3f);
        var sliceFar = MathF.Max(MathF.Min(_far, MaxSliceDepth), _sliceNear * 2f);
        _sliceScale = GridZ / MathF.Log2(sliceFar / _sliceNear);
        _sliceBias = -MathF.Log2(_sliceNear) * _sliceScale;
    }

    // The near and far planes of a projection (reversed Z, infinite far allowed; orthographic too).
    private static (float Near, float Far) ClipPlanes(in Matrix4x4 projection)
    {
        if (projection.M34 != 0f)
        {
            var near = projection.M43 / (projection.M33 + 1f);
            var far = projection.M33 == 0f ? float.PositiveInfinity : projection.M43 / projection.M33;
            return (MathF.Min(near, far), MathF.Max(near, far));
        }

        if (projection.M33 == 0f)
            return (0f, 1f);
        var a = projection.M43 / projection.M33;
        var b = a - 1f / projection.M33;
        return (MathF.Min(a, b), MathF.Max(a, b));
    }

    private void WriteHeader(Span<byte> destination, int count)
    {
        var f = MemoryMarshal.Cast<byte, float>(destination[..HeaderSize]);
        var viewProjection = _view * _projection;
        MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in viewProjection)).CopyTo(f);
        // View depth = −view z: the negated third column of the view matrix.
        f[16] = -_view.M13; f[17] = -_view.M23; f[18] = -_view.M33; f[19] = -_view.M43;
        f[20] = _sliceScale; f[21] = _sliceBias; f[22] = 0f; f[23] = 0f;
        var u = MemoryMarshal.Cast<byte, uint>(destination[..HeaderSize]);
        u[24] = (uint)count; u[25] = 0; u[26] = 0; u[27] = 0;
    }

    // Pass 0: the clustered lights, and the screen rectangles of each, on the workers.
    private void Bin(LightEnvironment lights)
    {
        _lightCount = 0;
        foreach (var light in lights.PointLights)
            AddCandidate(light);
        foreach (var light in lights.SpotLights)
            AddCandidate(light);
        if (_slices.Length < _lightCount)
        {
            _slices = new int[_lights.Length];
            _rects = new SliceRect[_lights.Length * GridZ];
        }

        var chunks = (_lightCount + LightsPerJob - 1) / LightsPerJob;
        if (chunks == 1)
            Execute(0, 0); // not worth waking a worker for
        else if (chunks > 1)
            (jobs ?? Jobs.Shared).Schedule(chunks, this, default, EngineMarkers.LightClusters).Complete();
    }

    private void AddCandidate(Light light)
    {
        if (!LightEnvironment.IsClustered(light))
            return;
        if (_lightCount == _lights.Length)
            Array.Resize(ref _lights, _lights.Length * 2);
        _lights[_lightCount++] = light;
    }

    /// <inheritdoc/>
    public void Execute(int chunk, int thread)
    {
        var end = Math.Min((chunk + 1) * LightsPerJob, _lightCount);
        for (var i = chunk * LightsPerJob; i < end; i++)
            _slices[i] = Bin(_lights[i], _rects.AsSpan(i * GridZ, GridZ));
    }

    private int CountLights(Span<float> data)
    {
        var count = 0;
        for (var i = 0; i < _lightCount; i++)
        {
            if (_slices[i] == 0)
                continue;
            if (count == MaxLights)
            {
                // shortcut: past the limit lights are dropped in list order, not by distance; sort by distance if a game hits it.
                if (!_warnedLights)
                {
                    _warnedLights = true;
                    Log.Warning($"Light clusters: more than {MaxLights} unshadowed lights in one view; the rest are dropped (MAX_CLUSTERED_LIGHTS).");
                }

                return count;
            }

            foreach (ref readonly var r in _rects.AsSpan(i * GridZ, _slices[i]))
                for (var y = r.Y0; y <= r.Y1; y++)
                    for (var x = r.X0; x <= r.X1; x++)
                        _counts[(r.Z * GridY + y) * GridX + x]++;

            PackLight(_lights[i], data.Slice(count * (LightStride / sizeof(float)), LightStride / sizeof(float)));
            count++;
        }

        return count;
    }

    private void WriteItems(int count)
    {
        var index = 0;
        for (var i = 0; i < _lightCount && index < count; i++)
        {
            if (_slices[i] == 0)
                continue;
            foreach (ref readonly var r in _rects.AsSpan(i * GridZ, _slices[i]))
                for (var y = r.Y0; y <= r.Y1; y++)
                    for (var x = r.X0; x <= r.X1; x++)
                    {
                        var c = (r.Z * GridY + y) * GridX + x;
                        if (_cursors[c] < _counts[c])
                            _items[_cursors[c]++] = (ushort)index;
                    }

            index++;
        }
    }

    private void PackLight(Light light, Span<float> f)
    {
        f.Clear();
        var position = light.Position - _origin;
        f[0] = position.X; f[1] = position.Y; f[2] = position.Z;
        f[7] = light.Intensity;
        f[8] = light.LinearColor.X; f[9] = light.LinearColor.Y; f[10] = light.LinearColor.Z;
        switch (light)
        {
            case PointLight point:
                f[3] = point.Range;
                break;
            case SpotLight spot:
                f[3] = spot.Range;
                f[4] = spot.Direction.X; f[5] = spot.Direction.Y; f[6] = spot.Direction.Z;
                f[11] = float.Cos(float.DegreesToRadians(spot.InnerConeAngle));
                f[12] = float.Cos(float.DegreesToRadians(spot.OuterConeAngle));
                f[13] = 1f; // a spot light
                break;
        }
    }

    // The light's bounding sphere in world space: a point light's range, a spot light's cone (Wronski, "Cull that cone").
    private static (Vector3 Center, float Radius) BoundingSphere(Light light)
    {
        if (light is not SpotLight spot)
            return (light.Position, light.SelectionRange);

        var range = spot.Range;
        var angle = float.DegreesToRadians(Math.Clamp(spot.OuterConeAngle, 0f, 90f));
        var cos = MathF.Cos(angle);
        if (cos <= 0f)
            return (spot.Position, range);
        var direction = Vector3.Normalize(spot.Direction);
        if (angle <= MathF.PI / 4f)
        {
            var radius = range / (2f * cos);
            return (spot.Position + direction * radius, radius);
        }

        return (spot.Position + direction * (range * cos), range * MathF.Sin(angle));
    }

    // The clusters a light's sphere reaches, as one screen rectangle per depth slice; returns how many slices.
    private int Bin(Light light, Span<SliceRect> rects)
    {
        var (center, radius) = BoundingSphere(light);
        var v = Vector3.Transform(center - _origin, _view);
        var depth = -v.Z;
        var dMin = MathF.Max(depth - radius, _near);
        var dMax = MathF.Min(depth + radius, _far);
        if (dMin > dMax || dMax <= 0f)
            return 0;
        dMin = MathF.Max(dMin, _sliceNear * 0.5f); // depths ≥ a positive near: corners project in front of the camera
        dMax = MathF.Max(dMax, dMin);

        int z0 = SliceOf(dMin), z1 = SliceOf(dMax), n = 0;
        for (var z = z0; z <= z1; z++)
        {
            // The part of the sphere inside this slice: its depths, and the radius of its widest cross-section.
            var sliceMin = z == 0 ? dMin : SliceDepth(z);
            var sliceMax = z == GridZ - 1 ? dMax : SliceDepth(z + 1);
            var a = MathF.Max(sliceMin, dMin);
            var b = MathF.Min(sliceMax, dMax);
            if (a > b)
                continue;
            var dz = depth < a ? a - depth : depth > b ? depth - b : 0f;
            var r = MathF.Sqrt(MathF.Max(radius * radius - dz * dz, 0f));
            if (!ScreenRect(v.X - r, v.X + r, v.Y - r, v.Y + r, a, b, out var rect))
                continue;
            rect.Z = z;
            rects[n++] = rect;
        }

        return n;
    }

    // The view depth where slice z starts (the inverse of SliceOf).
    private float SliceDepth(int z) => float.Exp2((z - _sliceBias) / _sliceScale);

    // The tiles a view-space box covers: its 8 corners projected (extremes of a perspective divide are at the corners).
    private bool ScreenRect(float x0, float x1, float y0, float y1, float d0, float d1, out SliceRect rect)
    {
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        for (var i = 0; i < 8; i++)
        {
            var corner = new Vector4((i & 1) == 0 ? x0 : x1, (i & 2) == 0 ? y0 : y1, (i & 4) == 0 ? -d0 : -d1, 1f);
            var clip = Vector4.Transform(corner, _projection);
            var w = clip.W > 1e-6f ? clip.W : 1e-6f;
            float nx = clip.X / w, ny = clip.Y / w;
            minX = MathF.Min(minX, nx); maxX = MathF.Max(maxX, nx);
            minY = MathF.Min(minY, ny); maxY = MathF.Max(maxY, ny);
        }

        rect = default;
        if (maxX < -1f || minX > 1f || maxY < -1f || minY > 1f)
            return false;
        rect.X0 = Tile(minX, GridX); rect.X1 = Tile(maxX, GridX);
        rect.Y0 = Tile(minY, GridY); rect.Y1 = Tile(maxY, GridY);
        return true;
    }

    // The tile of an NDC coordinate, as the shaders compute it.
    private static int Tile(float ndc, int tiles) => Math.Clamp((int)MathF.Floor((ndc * 0.5f + 0.5f) * tiles), 0, tiles - 1);
}

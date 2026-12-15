namespace MainframeEngine;

/// <summary>One texture (or a terrain layer) as the dev overlay's Textures panel lists it.</summary>
internal sealed class TextureReportRow
{
    public string Name = "";
    public int Width, Height;

    /// <summary>Longer side of the finest resident level, px.</summary>
    public int Resident;

    /// <summary>Longer side of the requested level, px; 0 when nothing drew it lately.</summary>
    public int Requested;
    public float MiB;
}

/// <summary>
/// What the renderer's textures cost and what streaming would keep of them (ADR 0302, phase 1): filled by
/// <see cref="MeshRenderer.CollectTextureReport"/>, shown by the dev overlay. "Streamed" bytes are what phase 2 would keep
/// resident with this frame's requests: streamable textures from their requested level (their tail when not drawn
/// lately), every other texture whole.
/// </summary>
internal sealed class TextureReport
{
    /// <summary>Rows of <see cref="Largest"/>.</summary>
    public const int MaxRows = 10;

    private static readonly string[] LayerNames = [.. Enumerable.Range(0, TerrainData.MaxLayers).Select(i => $"layer {i}")];

    private readonly (string Name, int Width, int Height, int Levels, ulong Bytes, int Requested, int Resident)[] _top =
        new (string, int, int, int, ulong, int, int)[MaxRows];
    private int _topCount, _layerCount;

    /// <summary>Whether requests were being recorded (the panel shows "—" for requests otherwise).</summary>
    public bool Tracking;

    public int Count, Streamable;
    public ulong ResidentBytes, StreamableBytes, StreamedBytes;

    /// <summary>The largest textures, largest first (terrain layer arrays count as one).</summary>
    public List<TextureReportRow> Largest { get; } = [];

    /// <summary>Every terrain splat material's layers with their requests.</summary>
    public List<TextureReportRow> Layers { get; } = [];

    public void Clear()
    {
        Count = Streamable = 0;
        ResidentBytes = StreamableBytes = StreamedBytes = 0;
        _topCount = _layerCount = 0;
    }

    /// <summary>
    /// A resident texture; <paramref name="requested"/> is its requested level (−1: none lately). A streamed one (phase 2)
    /// gives its <paramref name="resident"/> top level and <paramref name="fullBytes"/>, its whole chain's bytes:
    /// <paramref name="bytes"/> is then what is resident.
    /// </summary>
    public void AddTexture(string name, int width, int height, int levels, ulong bytes, int requested, bool streamable, int resident = 0,
        ulong fullBytes = 0)
    {
        Count++;
        ResidentBytes += bytes;
        if (fullBytes > 0)
        {
            Streamable++;
            StreamableBytes += fullBytes;
            StreamedBytes += bytes;
        }
        else if (streamable)
        {
            Streamable++;
            StreamableBytes += bytes;
            StreamedBytes += KeptBytes(bytes, width, height, levels, requested);
        }
        else
        {
            StreamedBytes += bytes;
        }

        Insert(name, width, height, levels, bytes, requested, resident);
    }

    /// <summary>A terrain splat material's three layer arrays, streamed as one (phase 3), at their finest layer request.</summary>
    public void AddTerrainArrays(int size, int levels, ulong bytes, int finest, int resident = 0, ulong fullBytes = 0)
    {
        var streamable = size > TextureMipRequest.TailSize && levels > 1;
        AddTexture("Terrain layer arrays", size, size, levels, bytes, finest, streamable, resident, fullBytes);
    }

    /// <summary>One layer of a terrain splat material (the arrays are <paramref name="size"/>²).</summary>
    public void AddLayer(TerrainLayer? layer, int index, int size, int requested, int resident = 0)
    {
        if (_layerCount == Layers.Count)
            Layers.Add(new TextureReportRow());
        var row = Layers[_layerCount++];
        row.Name = layer is { Name.Length: > 0 } ? layer.Name : LayerNames[index];
        (row.Width, row.Height, row.Resident, row.MiB) = (size, size, Math.Max(1, size >> resident), 0f);
        row.Requested = requested >= 0 ? Math.Max(1, size >> requested) : 0;
    }

    /// <summary>Publishes the largest textures and drops unused rows.</summary>
    public void Finish()
    {
        for (var i = 0; i < _topCount; i++)
        {
            if (i == Largest.Count)
                Largest.Add(new TextureReportRow());
            var (name, width, height, _, bytes, requested, resident) = _top[i];
            var row = Largest[i];
            var size = Math.Max(width, height);
            (row.Name, row.Width, row.Height, row.Resident) = (name, width, height, Math.Max(1, size >> resident));
            row.Requested = requested >= 0 ? Math.Max(1, size >> requested) : 0;
            row.MiB = (float)(bytes / (1024.0 * 1024.0));
        }

        if (Largest.Count > _topCount)
            Largest.RemoveRange(_topCount, Largest.Count - _topCount);
        if (Layers.Count > _layerCount)
            Layers.RemoveRange(_layerCount, Layers.Count - _layerCount);
    }

    // What phase 2 keeps of a streamable texture: from its requested level, the tail at least.
    private static ulong KeptBytes(ulong bytes, int width, int height, int levels, int requested)
    {
        var tail = TextureMipRequest.TailLevel(width, height);
        var from = requested >= 0 ? Math.Min(requested, tail) : tail;
        return TextureMipRequest.BytesFrom(bytes, width, height, levels, from);
    }

    private void Insert(string name, int width, int height, int levels, ulong bytes, int requested, int resident)
    {
        var at = _topCount;
        while (at > 0 && _top[at - 1].Bytes < bytes)
            at--;
        if (at >= MaxRows)
            return;
        var last = Math.Min(_topCount, MaxRows - 1);
        for (var i = last; i > at; i--)
            _top[i] = _top[i - 1];
        _top[at] = (name, width, height, levels, bytes, requested, resident);
        _topCount = Math.Min(_topCount + 1, MaxRows);
    }
}

using System.Numerics;

namespace MainframeEngine;

/// <content>The chunks: meshes and their levels, collision shapes and water, built from the data and rebuilt where it is edited.</content>
public sealed partial class TerrainGround
{
    /// <summary>
    /// Shows, per chunk, the coarsest level whose error seen from <paramref name="localCamera"/> (terrain-local) is at
    /// most one pixel. Allocation-free.
    /// </summary>
    internal void UpdateLods(Vector3 localCamera)
    {
        var data = _data;
        var chunkSize = _chunkQuads * data.VertexSpacing;
        var scale = LodPixelsPerRadian * MathF.Max(LodBias, 0.01f);
        var min = data.ChunkMin;
        var max = data.ChunkMax;
        for (var cz = 0; cz < _chunks; cz++)
            for (var cx = 0; cx < _chunks; cx++)
            {
                var c = cz * _chunks + cx;
                var dx = Gap(localCamera.X, cx * chunkSize, (cx + 1) * chunkSize);
                var dy = Gap(localCamera.Y, min[c], max[c]);
                var dz = Gap(localCamera.Z, cz * chunkSize, (cz + 1) * chunkSize);
                var distance = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                var level = 0;
                for (var l = _levels - 1; l > 0; l--)
                {
                    if (_lodErrors[c * _levels + l] * scale <= distance)
                    {
                        level = l;
                        break;
                    }
                }

                ShowLod(c, level);
            }

        static float Gap(float v, float lo, float hi) => v < lo ? lo - v : v > hi ? v - hi : 0f;
    }

    private void ShowLod(int chunk, int level)
    {
        var current = _currentLod[chunk];
        if (current == level)
            return;
        _currentLod[chunk] = (byte)level;
        _host?.OnLevel(chunk, current, level);
    }

    // ── Building ───────────────────────────────────────────────────────────────

    /// <summary>Builds the chunks (meshes, collision, water), on any thread as long as it is not in a world. No-op when built.</summary>
    internal void Build()
    {
        if (_built)
            return;
        var data = _data;
        data.EnsureLoaded();
        _chunkQuads = data.ChunkQuads;
        _chunks = data.ChunksPerSide;
        _levels = data.Profile == TerrainProfile.Realistic ? LevelCount(_chunkQuads) : 1;
        var count = _chunks * _chunks;
        _levelIndices = new int[_levels][];
        for (var level = 0; level < _levels; level++)
            _levelIndices[level] = BuildIndices(_chunkQuads >> level, data.Diagonal, skirts: _levels > 1);
        _meshes = new ArrayMesh[count * _levels];
        _lodErrors = new float[count * _levels];
        _currentLod = new byte[count];
        _pendingCollision = new bool[count];
        _shapes = data.CollisionMode == TerrainCollisionMode.None ? [] : new ConcavePolygonShape3D?[count];
        for (var cz = 0; cz < _chunks; cz++)
            for (var cx = 0; cx < _chunks; cx++)
            {
                var c = cz * _chunks + cx;
                ComputeErrors(cx, cz);
                for (var level = 0; level < _levels; level++)
                {
                    var n = (_chunkQuads >> level) + 1;
                    var vertices = n * n + (_levels > 1 ? 4 * n : 0);
                    var positions = new Vector3[vertices];
                    var normals = new Vector3[vertices];
                    var uvs = new Vector2[vertices];
                    FillLevel(cx, cz, level, positions, normals, uvs);
                    var mesh = new ArrayMesh { Ground = data, GroundChunk = new Vector2I(cx, cz) };
                    mesh.AddSurface(positions, normals, uvs, level == 0 ? FinestIndices(cx, cz) : _levelIndices[level]);
                    _meshes[c * _levels + level] = mesh;
                }

                if (_shapes.Length > 0)
                    _shapes[c] = new ConcavePolygonShape3D { Faces = BuildFaces(c, null) };
            }

        _water = new ArrayMesh?[count];
        for (var cz = 0; cz < _chunks; cz++)
            for (var cx = 0; cx < _chunks; cx++)
                RebuildWater(cx, cz);
        UpdateWetBounds();

        _built = true;
        _builtVersion = data.Version;
        for (var edge = 0; edge < 4; edge++)
            _neighbors[edge]?.RebuildBorder(edge ^ 1, 0, int.MaxValue); // their edge normals can read these heights now
        if (MacroTextureEnabled && _macro is null) // not already baked by a RebakeMacroTexture before the build
            StartMacroBake();
    }

    private static int LevelCount(int chunkQuads)
    {
        var levels = 1;
        while (levels < MaxLodLevels && (chunkQuads >> levels) >= 2 && ((chunkQuads >> levels) & 1) == 0)
            levels++;
        return levels;
    }

    /// <summary>
    /// The index list of a level with <paramref name="n"/> quads per side: the grid's triangles (two per quad, by the
    /// diagonal rule on the level's own grid, whose parity matches the global one because chunk origins are even), then
    /// the skirt (each edge segment twice, once per winding, so it hides cracks from either side).
    /// </summary>
    internal static int[] BuildIndices(int n, TerrainDiagonal diagonal, bool skirts)
    {
        var stride = n + 1;
        var indices = new int[n * n * 6 + (skirts ? 4 * n * 12 : 0)];
        Span<int> corners = stackalloc int[6];
        Span<int> quad = stackalloc int[4];
        var k = 0;
        for (var b = 0; b < n; b++)
            for (var a = 0; a < n; a++)
            {
                quad[0] = b * stride + a;
                quad[1] = quad[0] + 1;
                quad[2] = quad[0] + stride;
                quad[3] = quad[2] + 1;
                TerrainGrid.QuadCorners(TerrainGrid.IsDiagonalB(diagonal, a, b), corners);
                for (var t = 0; t < 6; t++)
                    indices[k++] = quad[corners[t]];
            }

        if (!skirts)
            return indices;
        var skirtBase = stride * stride;
        for (var edge = 0; edge < 4; edge++)
            for (var e = 0; e < n; e++)
            {
                var t0 = EdgeVertex(edge, e, n);
                var t1 = EdgeVertex(edge, e + 1, n);
                var s0 = skirtBase + edge * stride + e;
                var s1 = s0 + 1;
                indices[k++] = t0; indices[k++] = s0; indices[k++] = t1;
                indices[k++] = t1; indices[k++] = s0; indices[k++] = s1;
                indices[k++] = t0; indices[k++] = t1; indices[k++] = s0;
                indices[k++] = t1; indices[k++] = s1; indices[k++] = s0;
            }

        return indices;
    }

    // The grid vertex at step e along edge 0 (z = 0), 1 (z = max), 2 (x = 0) or 3 (x = max).
    private static int EdgeVertex(int edge, int e, int n) => edge switch
    {
        0 => e,
        1 => n * (n + 1) + e,
        2 => e * (n + 1),
        _ => e * (n + 1) + n,
    };

    /// <summary>Writes level <paramref name="level"/> of a chunk: grid vertices, then the skirt ring (4 edges × (n + 1)).</summary>
    private void FillLevel(int cx, int cz, int level, Span<Vector3> positions, Span<Vector3> normals, Span<Vector2> uvs)
    {
        var data = _data;
        var bed = data.BedHeights;
        var grid = data.Grid;
        var stride = data.VerticesPerSide;
        var spacing = data.VertexSpacing;
        var inverseSize = 1f / grid.Size;
        var step = 1 << level;
        var n = _chunkQuads >> level;
        var row = n + 1;
        for (var b = 0; b <= n; b++)
            for (var a = 0; a <= n; a++)
            {
                var gi = cx * _chunkQuads + a * step;
                var gj = cz * _chunkQuads + b * step;
                var v = b * row + a;
                positions[v] = new Vector3(a * step * spacing, bed[gj * stride + gi], b * step * spacing);
                normals[v] = VertexNormal(data, gi, gj);
                uvs[v] = new Vector2(gi * spacing * inverseSize, gj * spacing * inverseSize);
            }

        if (_levels <= 1)
            return;
        Span<float> depths = stackalloc float[_chunkQuads >> (_levels - 1)];
        var last = _chunks - 1;
        var skirtBase = row * row;
        for (var edge = 0; edge < 4; edge++)
        {
            // Edges on the map border have nothing to hide: their skirt collapses (degenerate, invisible), unless a neighbouring
            // terrain continues the ground there (ADR 0296).
            var border = _neighbors[edge] is null && edge switch { 0 => cz == 0, 1 => cz == last, 2 => cx == 0, _ => cx == last };
            if (!border)
                SkirtDepths(cx, cz, edge, depths);
            for (var e = 0; e <= n; e++)
            {
                var top = EdgeVertex(edge, e, n);
                var s = skirtBase + edge * row + e;
                if (border)
                {
                    positions[s] = positions[top];
                }
                else
                {
                    var stretch = Math.DivRem(e * depths.Length, n, out var within);
                    var drop = within == 0 && stretch > 0 ? Math.Max(depths[stretch - 1], depths[Math.Min(stretch, depths.Length - 1)]) : depths[stretch];
                    positions[s] = positions[top] - new Vector3(0f, drop, 0f);
                }

                normals[s] = normals[top];
                uvs[s] = uvs[top];
            }
        }
    }

    /// <summary>
    /// How far the skirt hangs along an edge, for each quad of the coarsest level: by as much as two levels can be apart there, and one quad of the finest. Not deeper, because it would
    /// hang into a cave below.
    /// </summary>
    private void SkirtDepths(int cx, int cz, int edge, Span<float> depths)
    {
        var bed = _data.BedHeights;
        var stride = _data.VerticesPerSide;
        var along = edge < 2 ? 1 : stride;
        var start = (cz * _chunkQuads + (edge == 1 ? _chunkQuads : 0)) * stride + cx * _chunkQuads + (edge == 3 ? _chunkQuads : 0);
        var length = 1 << (_levels - 1);
        for (var q = 0; q < depths.Length; q++)
        {
            var (above, below) = (0f, 0f);
            for (var step = 2; step <= length; step <<= 1)
            {
                for (var from = q * length; from < (q + 1) * length; from += step)
                {
                    var (h0, h1) = (bed[start + from * along], bed[start + (from + step) * along]);
                    for (var i = 1; i < step; i++)
                    {
                        var apart = h0 + (h1 - h0) * i / step - bed[start + (from + i) * along];
                        (above, below) = (MathF.Max(above, apart), MathF.Min(below, apart));
                    }
                }
            }

            depths[q] = above - below + _data.VertexSpacing;
        }
    }

    /// <summary>Each level's largest deviation from LOD 0 over the chunk.</summary>
    private void ComputeErrors(int cx, int cz)
    {
        var data = _data;
        var bed = data.BedHeights;
        var stride = data.VerticesPerSide;
        var c = cz * _chunks + cx;
        for (var level = 1; level < _levels; level++)
        {
            var step = 1 << level;
            var n = _chunkQuads >> level;
            var error = 0f;
            for (var b = 0; b < n; b++)
                for (var a = 0; a < n; a++)
                {
                    var i0 = cx * _chunkQuads + a * step;
                    var j0 = cz * _chunkQuads + b * step;
                    var h00 = bed[j0 * stride + i0];
                    var h10 = bed[j0 * stride + i0 + step];
                    var h01 = bed[(j0 + step) * stride + i0];
                    var h11 = bed[(j0 + step) * stride + i0 + step];
                    var diagonalB = TerrainGrid.IsDiagonalB(data.Diagonal, a, b);
                    for (var fz = 0; fz <= step; fz++)
                        for (var fx = 0; fx <= step; fx++)
                        {
                            var coarse = TerrainGrid.Interpolate(diagonalB, h00, h10, h01, h11, (float)fx / step, (float)fz / step);
                            error = MathF.Max(error, MathF.Abs(bed[(j0 + fz) * stride + i0 + fx] - coarse));
                        }
                }

            _lodErrors[c * _levels + level] = error;
        }

        if (HasHole(cx, cz)) // only the finest level has the hole
            _lodErrors.AsSpan(c * _levels + 1, _levels - 1).Fill(float.PositiveInfinity);
    }

    private bool HasHole(int cx, int cz)
    {
        var holes = _data.HoleQuads;
        if (holes.IsEmpty)
            return false;
        for (var j = 0; j < _chunkQuads; j++)
            if (holes.Slice((cz * _chunkQuads + j) * _data.Quads + cx * _chunkQuads, _chunkQuads).Contains(true))
                return true;
        return false;
    }

    /// <summary>The triangles of a chunk's finest level: those that all chunks share, or fewer where it has a hole.</summary>
    private int[] FinestIndices(int cx, int cz)
    {
        var all = _levelIndices[0];
        if (!HasHole(cx, cz))
            return all;
        var kept = new List<int>(all.Length);
        var ground = _chunkQuads * _chunkQuads;
        for (var q = 0; q < ground; q++)
            if (!_data.IsHoleQuad(cx * _chunkQuads + q % _chunkQuads, cz * _chunkQuads + q / _chunkQuads))
                kept.AddRange(all.AsSpan(q * 6, 6));
        if (kept.Count == 0)
            kept.AddRange([0, 0, 0]); // a mesh needs a triangle, if one without any area
        else
            KeepSkirt(cx, cz, all.AsSpan(ground * 6), kept);
        return [.. kept];
    }

    // It hangs from the ground, so not where the ground beside it is gone: there it would close the hole.
    private void KeepSkirt(int cx, int cz, ReadOnlySpan<int> skirt, List<int> kept)
    {
        var last = _chunkQuads - 1;
        for (var q = 0; q * 12 < skirt.Length; q++)
        {
            var (edge, e) = Math.DivRem(q, _chunkQuads);
            var (a, b) = edge switch { 0 => (e, 0), 1 => (e, last), 2 => (0, e), _ => (last, e) };
            if (!_data.IsHoleQuad(cx * _chunkQuads + a, cz * _chunkQuads + b))
                kept.AddRange(skirt.Slice(q * 12, 12));
        }
    }

    private void OnHoles(Rect2I chunks)
    {
        for (var cz = chunks.Position.Y; cz < chunks.End.Y; cz++)
        {
            for (var cx = chunks.Position.X; cx < chunks.End.X; cx++)
            {
                var c = cz * _chunks + cx;
                var surface = _meshes[c * _levels].GetSurface(0);
                if (!HasHole(cx, cz) && ReferenceEquals(surface.Indices, _levelIndices[0]))
                    continue;
                surface.Indices = FinestIndices(cx, cz);
                ComputeErrors(cx, cz);
                if (_shapes.Length > 0)
                    RebuildCollision(c);
            }
        }
    }

    /// <summary>The chunk's LOD 0 grid triangles as a face list (copied from the level-0 mesh, so they match bit for bit).</summary>
    private Vector3[] BuildFaces(int chunk, Vector3[]? reuse)
    {
        var positions = _meshes[chunk * _levels].GetSurface(0).Positions;
        var indices = _meshes[chunk * _levels].GetSurface(0).Indices;
        var count = ReferenceEquals(indices, _levelIndices[0]) ? _chunkQuads * _chunkQuads * 6 : GroundIndices(indices);
        var faces = reuse is { Length: var length } && length == count ? reuse : new Vector3[count];
        for (var k = 0; k < count; k++)
            faces[k] = positions[indices[k]];
        return faces;
    }

    // Without the skirt, whose vertices come after those of the grid.
    private int GroundIndices(int[] indices)
    {
        var skirt = (_chunkQuads + 1) * (_chunkQuads + 1);
        var count = indices.Length;
        while (count > 3 && (indices[count - 1] >= skirt || indices[count - 2] >= skirt || indices[count - 3] >= skirt))
            count -= 3;
        return count;
    }

    private void RebuildChunk(int cx, int cz, bool collision)
    {
        var c = cz * _chunks + cx;
        RebuildWater(cx, cz);
        ComputeErrors(cx, cz);
        FillChunk(cx, cz);
        if (_shapes.Length == 0)
            return;
        if (collision)
            RebuildCollision(c);
        else
            _pendingCollision[c] = true;
    }

    private void FillChunk(int cx, int cz)
    {
        var c = cz * _chunks + cx;
        for (var level = 0; level < _levels; level++)
        {
            var surface = _meshes[c * _levels + level].GetSurface(0);
            FillLevel(cx, cz, level, surface.Positions, surface.Normals, surface.UVs);
            surface.NotifyChanged();
        }
    }

    private void RebuildCollision(int chunk)
    {
        _pendingCollision[chunk] = false;
        if (_shapes[chunk] is not { } shape)
            return;
        shape.JoltBuild?.Finish(); // it reads the faces that are about to change
        shape.Faces = BuildFaces(chunk, shape.Faces);
        _host?.OnCollision(chunk);
    }

    /// <summary>Rebuilds the collision of chunks whose meshes changed while an edit recorded.</summary>
    internal void FlushPendingCollision()
    {
        for (var c = 0; c < _pendingCollision.Length; c++)
            if (_pendingCollision[c])
                RebuildCollision(c);
    }

    private void RefreshAll()
    {
        for (var cz = 0; cz < _chunks; cz++)
            for (var cx = 0; cx < _chunks; cx++)
                RebuildChunk(cx, cz, collision: true);
        UpdateWetBounds();
        Foliage.RebuildAll();
        _host?.OnGroundMoved(new Rect2I(0, 0, _data.VerticesPerSide, _data.VerticesPerSide));
        _builtVersion = _data.Version;
    }

    private void OnDataEdited(TerrainLayers layers, Rect2I rect, bool fromUndo)
    {
        var data = _data;
        Rect2I cells, chunks;
        var perQuad = data.CellsPerQuad;
        if (layers is TerrainLayers.Height or TerrainLayers.Water)
        {
            // Quads around the touched vertices, in cells.
            var q0x = Math.Max(rect.Position.X - 1, 0);
            var q0z = Math.Max(rect.Position.Y - 1, 0);
            var q1x = Math.Min(rect.End.X, data.Quads);
            var q1z = Math.Min(rect.End.Y, data.Quads);
            cells = new Rect2I(q0x * perQuad, q0z * perQuad, Math.Max(q1x - q0x, 0) * perQuad, Math.Max(q1z - q0z, 0) * perQuad);

            // Vertex normals use the neighbours: chunks holding a vertex within one of the rectangle rebuild.
            var q = data.ChunkQuads;
            var n = data.ChunksPerSide;
            var x0 = Math.Max(rect.Position.X - 1, 0);
            var z0 = Math.Max(rect.Position.Y - 1, 0);
            var x1 = Math.Min(rect.End.X, data.VerticesPerSide - 1);   // inclusive
            var z1 = Math.Min(rect.End.Y, data.VerticesPerSide - 1);
            var cx0 = Math.Max(0, (x0 - 1) / q);
            var cz0 = Math.Max(0, (z0 - 1) / q);
            var cx1 = Math.Min(n - 1, x1 / q);
            var cz1 = Math.Min(n - 1, z1 / q);
            chunks = new Rect2I(cx0, cz0, cx1 - cx0 + 1, cz1 - cz0 + 1);
            if (_built)
            {
                var collision = _edit is not { IsActive: true };
                for (var cz = cz0; cz <= cz1; cz++)
                    for (var cx = cx0; cx <= cx1; cx++)
                        RebuildChunk(cx, cz, collision);
                if (layers == TerrainLayers.Water || _wetBounds is { IsEmpty: false })
                    UpdateWetBounds();
                _host?.OnGroundMoved(rect);
                _builtVersion = data.Version;
                NotifyNeighbors(rect);
            }
        }
        else
        {
            cells = rect;
            var c = data.ChunkQuads * perQuad;
            var n = data.ChunksPerSide;
            var cx0 = Math.Min(rect.Position.X / c, n - 1);
            var cz0 = Math.Min(rect.Position.Y / c, n - 1);
            var cx1 = Math.Min(Math.Max(rect.End.X - 1, 0) / c, n - 1);
            var cz1 = Math.Min(Math.Max(rect.End.Y - 1, 0) / c, n - 1);
            chunks = new Rect2I(cx0, cz0, cx1 - cx0 + 1, cz1 - cz0 + 1);
            if (_built)
            {
                if (layers == TerrainLayers.Holes)
                    OnHoles(chunks);
                _builtVersion = data.Version;
            }
        }

        if (MacroTextureEnabled && _built)
        {
            _macroDirty = true;
            _macroQuiet = 0f;
        }

        var change = new TerrainChange(layers, cells, chunks, fromUndo);
        Foliage.OnChanged(change);
        Changed?.Invoke(change);
    }

    // A neighbour's edge normals read the two rows of vertices next to the shared edge: its facing chunks refill.
    private void NotifyNeighbors(Rect2I rect)
    {
        var q = _data.Quads;
        int x0 = rect.Position.X, x1 = rect.End.X - 1, z0 = rect.Position.Y, z1 = rect.End.Y - 1; // touched vertices, inclusive
        if (z0 <= 1)
            _neighbors[0]?.RebuildBorder(1, x0, x1);
        if (z1 >= q - 1)
            _neighbors[1]?.RebuildBorder(0, x0, x1);
        if (x0 <= 1)
            _neighbors[2]?.RebuildBorder(3, z0, z1);
        if (x1 >= q - 1)
            _neighbors[3]?.RebuildBorder(2, z0, z1);
    }

    // ── Water (ponds and lakes from the water layer) ───────────────────────────

    /// <summary>Makes chunk (<paramref name="cx"/>, <paramref name="cz"/>)'s water surface anew, or none.</summary>
    private void RebuildWater(int cx, int cz)
    {
        var c = cz * _chunks + cx;
        if (TerrainWaterMesh.Build(_data, cx, cz) is { } surface)
        {
            var mesh = new ArrayMesh();
            mesh.AddSurface(surface);
            _water[c] = mesh;
        }
        else if (_water[c] is null)
        {
            return;
        }
        else
        {
            _water[c] = null;
        }

        if (_built)
            _host?.OnWater(c);
    }

    /// <summary>The terrain-local box of every wet vertex, bed to surface (empty when the map is dry).</summary>
    private void UpdateWetBounds()
    {
        var data = _data;
        var water = data.WaterPixels;
        var heights = data.Heights;
        var bed = data.BedHeights;
        var stride = data.VerticesPerSide;
        var spacing = data.VertexSpacing;
        var bounds = Aabb.Empty;
        for (var j = 0; j < stride; j++)
            for (var i = 0; i < stride; i++)
            {
                var k = j * stride + i;
                if (water[k * 4] == 0)
                    continue;
                bounds = bounds.Encapsulate(new Vector3(i * spacing, heights[k], j * spacing));
                bounds = bounds.Encapsulate(new Vector3(i * spacing, bed[k], j * spacing));
            }

        // Wet triangles reach one quad beyond their wet vertices.
        _wetBounds = bounds.IsEmpty ? bounds : new Aabb(bounds.Min - new Vector3(spacing, 0f, spacing), bounds.Max + new Vector3(spacing, 0f, spacing));
    }
}

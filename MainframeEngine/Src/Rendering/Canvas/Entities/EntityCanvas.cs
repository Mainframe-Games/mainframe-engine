using System.Numerics;
using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The <see cref="Sprite"/>s of a tree's entities on the canvas of its root viewport (ADR 0362). Each frame the job workers go over the chunks and keep what is on the
/// screen; a radix sort orders it; the workers write the vertices to where <see cref="CanvasFrame"/> has the nodes' too.
/// </summary>
internal sealed class EntityCanvas(World world) : IJobChunk
{
    private const int RowsPerSlice = 1024;
    private const int RowsForJobs = 2048; // fewer are done before a sleeping worker would have started
    private const float LeastAlpha = 0.007f; // as CanvasCuller

    private static readonly ProfilerMarker s_marker = new("Entity sprites", ProfilerCategory.Render);

    private readonly Query _query = world.Query<Sprite, LocalTransform2D>();
    private Slice[] _slices = new Slice[16];
    private Row[] _rows = [];
    private Key[] _keys = [];
    private int[] _order = [];
    private int[] _scratch = [];
    private int _count;
    private int _next;

    private bool _writes; // what the jobs do
    private Transform2D _world;
    private Transform2D _screen;
    private Rect2 _clip;
    private CanvasFrame _frame = null!;
    private int _first;
    private int _length;
    private int _firstVertex;
    private int _firstIndex;

    private struct Slice
    {
        public ChunkView Chunk;
        public int Start;
        public int Used;
    }

    private struct Row
    {
        public Transform2D Place; // on the canvas
        public Vector4 Color;
        public Rect2 Target; // a flip is a negative size
        public Rect2 Uv;
        public ResourceHandle<Texture2D> Texture;
        public ResourceHandle<Material> Material;
        public uint LightMask;
        public int Layer;
        public int Z;
        public CanvasSampler Sampler;
        public bool Local; // its shader moves the vertices
    }

    /// <summary>The order: layer, z and order; then the height and the entity whose part it is; then the place among the parts.</summary>
    private struct Key
    {
        public ulong Main;
        public ulong Group;
        public ulong Part;
    }

    /// <summary>Sprites on the screen in this frame.</summary>
    public int Count => _count;

    /// <summary>The layer and z of the next sprite to draw; false after the last.</summary>
    public bool TryPeek(out int layer, out int z)
    {
        (layer, z) = (0, 0);
        if (_next >= _count)
            return false;
        ref readonly var row = ref _rows[_order[_next]];
        (layer, z) = (row.Layer, row.Z);
        return true;
    }

    /// <summary>Whether a sprite is on <paramref name="layer"/>. Before the first <see cref="Append"/>.</summary>
    public bool Any(int layer)
    {
        for (var i = 0; i < _count; i++)
        {
            var at = _rows[_order[i]].Layer;
            if (at >= layer)
                return at == layer;
        }

        return false;
    }

    /// <summary>Finds what is on the screen, and its order.</summary>
    /// <param name="canvas">From layer 0 to the target's pixels.</param>
    /// <param name="screen">From the other layers to the target's pixels.</param>
    /// <param name="clip">What is seen, in the target's pixels.</param>
    /// <param name="jobs">The workers; null for the shared ones.</param>
    public void Gather(in Transform2D canvas, in Transform2D screen, Rect2 clip, JobScheduler? jobs = null)
    {
        (_count, _next) = (0, 0);
        if (_query.IsEmpty)
            return;
        using var scope = s_marker.Auto();
        (_world, _screen, _clip, _writes) = (canvas, screen, clip, false);
        var total = 0;
        var slices = 0;
        foreach (var chunk in _query)
        {
            for (var first = 0; first < chunk.Count; first += RowsPerSlice)
            {
                if (slices == _slices.Length)
                    Array.Resize(ref _slices, slices * 2);
                var count = Math.Min(RowsPerSlice, chunk.Count - first);
                _slices[slices++] = new Slice { Chunk = chunk.Slice(first, count), Start = total };
                total += count;
            }
        }

        if (_rows.Length < total)
        {
            var size = Math.Max(total, _rows.Length * 2);
            (_rows, _keys, _order, _scratch) = (new Row[size], new Key[size], new int[size], new int[size]);
        }

        Run(slices, total, jobs);
        for (var i = 0; i < slices; i++)
        {
            for (var k = 0; k < _slices[i].Used; k++)
                _order[_count++] = _slices[i].Start + k;
        }

        Array.Clear(_slices, 0, slices); // they hold chunks
        Sort();
    }

    /// <summary>
    /// Draws the next sprites, up to the first that is on a layer above <paramref name="layer"/>, or on it with a z of at least <paramref name="z"/>.
    /// </summary>
    public void Append(CanvasFrame frame, int layer, int z, Vector4 modulate, in Transform2D canvas, IReadOnlyList<PointLight2D>? lights, int lightBase, JobScheduler? jobs = null)
    {
        var first = _next;
        while (_next < _count && _rows[_order[_next]] is var row && (row.Layer < layer || (row.Layer == layer && row.Z < z)))
            _next++;
        if (_next == first)
            return;
        using var scope = s_marker.Auto();
        (_frame, _first, _length, _writes) = (frame, first, _next - first, true);
        (_firstVertex, _firstIndex) = frame.Reserve(_length * 4, _length * 6, _length);

        // The batches, on this thread: what looks the same is one draw.
        var batches = frame.Batches;
        var before = default(Row);
        var beforeMask = 0u;
        var texture = default(Texture2D);
        var material = default(Material);
        var blend = CanvasBlendMode.Mix;
        var moved = false;
        var inverse = canvas.AffineInverse();
        for (var i = 0; i < _length; i++)
        {
            ref var sprite = ref _rows[_order[first + i]];
            if (i == 0 || sprite.Material != before.Material)
            {
                material = sprite.Material.Value;
                moved = material is ShaderMaterial { Shader.HasVertexFunction: true };
                blend = CanvasFrame.BlendOf(material);
            }

            if (i == 0 || sprite.Texture != before.Texture)
                texture = sprite.Texture.Value;
            var mask = lights is null ? 0u : i > 0 && sprite.LightMask == before.LightMask && sprite.Z == before.Z ? beforeMask : CanvasFrame.LightsOf(lights, lightBase, sprite.LightMask, sprite.Z);
            sprite.Local = moved;
            if (i > 0 && !moved && sprite.Material == before.Material && sprite.Texture == before.Texture && sprite.Sampler == before.Sampler && mask == beforeMask)
            {
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(batches)[^1].IndexCount += 6;
            }
            else
            {
                batches.Add(new CanvasBatch
                {
                    FirstIndex = _firstIndex + i * 6,
                    IndexCount = 6,
                    Texture = texture,
                    Sampler = sprite.Sampler,
                    Primitive = CanvasPrimitive.Triangles,
                    Material = material,
                    Blend = blend,
                    CanvasModulate = modulate,
                    Model = moved ? inverse * (sprite.Layer == 0 ? _world : _screen) * sprite.Place : Transform2D.Identity,
                    CanvasTransform = moved ? canvas : Transform2D.Identity,
                    LocalVertices = moved,
                    LightMask = mask,
                });
            }

            before = sprite;
            beforeMask = mask;
        }

        Run((_length + RowsPerSlice - 1) / RowsPerSlice, _length, jobs);
        _frame = null!;
    }

    private void Run(int chunks, int rows, JobScheduler? jobs)
    {
        if (rows >= RowsForJobs)
        {
            (jobs ?? Jobs.Shared).Schedule(chunks, this, default, s_marker).Complete();
            return;
        }

        for (var i = 0; i < chunks; i++)
            ((IJobChunk)this).Execute(i, 0);
    }

    void IJobChunk.Execute(int chunk, int thread)
    {
        if (_writes)
            Write(chunk * RowsPerSlice, Math.Min(_length, (chunk + 1) * RowsPerSlice));
        else
            Find(ref _slices[chunk]);
    }

    private void Find(ref Slice slice)
    {
        var chunk = slice.Chunk;
        var sprites = chunk.ReadColumn<Sprite>();
        var places = chunk.Has<GlobalTransform2D>() ? chunk.ReadColumn<GlobalTransform2D>() : default;
        var locals = places.IsEmpty ? chunk.ReadColumn<LocalTransform2D>() : default;
        var orders = chunk.Has<DrawOrder>() ? chunk.ReadColumn<DrawOrder>() : default;
        var looks = chunk.Has<CanvasLook>() ? chunk.ReadColumn<CanvasLook>() : default;
        var plain = new CanvasLook();
        var used = slice.Start;
        var handle = default(ResourceHandle<Texture2D>);
        var texture = default(Texture2D);
        var texel = Vector2.One;
        for (var i = 0; i < sprites.Length; i++)
        {
            ref readonly var sprite = ref sprites[i];
            if (!sprite.Visible || !(sprite.Color.A >= LeastAlpha))
                continue;
            if (sprite.Texture != handle || i == 0)
            {
                handle = sprite.Texture;
                texture = handle.Value;
                texel = texture is null ? Vector2.One : new Vector2(1f / Math.Max(1, texture.Width), 1f / Math.Max(1, texture.Height));
            }

            if (texture is null)
                continue;
            var order = orders.IsEmpty ? default : orders[i];
            var place = places.IsEmpty ? GlobalTransform2D.From(locals[i]).Value : places[i].Value;
            var region = sprite.Region.Size == Vector2.Zero ? new Rect2(0f, 0f, texture.Width, texture.Height) : sprite.Region;
            var size = Vector2.Abs(region.Size);
            var target = new Rect2(sprite.Centered ? sprite.Offset - size / 2f : sprite.Offset, size);
            if (!_clip.Intersects(target.Transformed((order.Layer == 0 ? _world : _screen) * place), includeBorders: true))
                continue;

            if (sprite.FlipH != region.Size.X < 0f)
                (target.Position.X, target.Size.X) = (target.Position.X + size.X, -size.X);
            if (sprite.FlipV != region.Size.Y < 0f)
                (target.Position.Y, target.Size.Y) = (target.Position.Y + size.Y, -size.Y);
            ref readonly var look = ref (looks.IsEmpty ? ref plain : ref looks[i]);
            _keys[used] = KeyOf(chunk.Entities[i], order, place.Origin.Y);
            _rows[used++] = new Row
            {
                Place = place,
                Color = new Vector4(sprite.Color.R, sprite.Color.G, sprite.Color.B, sprite.Color.A),
                Target = target,
                Uv = new Rect2(region.Position * texel, size * texel),
                Texture = handle,
                Material = look.Material,
                LightMask = look.LightMask,
                Layer = Math.Clamp(order.Layer, -512, 511),
                Z = Math.Clamp(order.Z, CanvasCuller.ZMin, CanvasCuller.ZMax),
                Sampler = CanvasFrame.SamplerFor(look.Filter, look.Repeat),
            };
        }

        slice.Used = used - slice.Start;
    }

    private Key KeyOf(Entity entity, in DrawOrder order, float y)
    {
        var group = order;
        var whose = entity;
        var part = 0u;
        if (order.Sort == DepthSort.WithParent)
        {
            // Of the first above that is not a part itself.
            while (group.Sort == DepthSort.WithParent && world.TryGet<Parent>(whose, out var parent) && !parent.Value.IsNull)
            {
                whose = parent.Value;
                group = world.TryGet<DrawOrder>(whose, out var above) ? above : default;
            }

            if (whose != entity)
            {
                part = Biased(order.Order < 0 ? order.Order : order.Order == int.MaxValue ? int.MaxValue : order.Order + 1);
                y = world.TryGet<GlobalTransform2D>(whose, out var place) ? place.Value.Origin.Y : y;
            }
        }

        if (part == 0u)
            part = Biased(0);
        var main = ((ulong)(uint)(Math.Clamp(order.Layer, -512, 511) + 512) << 46) | ((ulong)(uint)(Math.Clamp(order.Z, CanvasCuller.ZMin, CanvasCuller.ZMax) - CanvasCuller.ZMin) << 32) | Biased(group.Order);
        return new Key
        {
            Main = main,
            Group = ((group.Sort == DepthSort.ByY ? (ulong)Sortable(y) : 0ul) << 32) | (uint)whose.Index,
            Part = ((ulong)part << 32) | (whose == entity ? 0u : (uint)entity.Index),
        };

        static uint Biased(int value) => (uint)value ^ 0x80000000u;
    }

    // Unsigned integers in the order of the numbers.
    private static uint Sortable(float value)
    {
        var bits = BitConverter.SingleToUInt32Bits(value + 0f); // no negative zero
        return (bits & 0x80000000u) != 0 ? ~bits : bits | 0x80000000u;
    }

    // Least significant byte first, leaving out the bytes that all the keys have in common, which most are.
    [SkipLocalsInit]
    private void Sort()
    {
        if (_count < 2)
            return;
        ref readonly var one = ref _keys[_order[0]];
        var (main, group, part) = (0ul, 0ul, 0ul);
        for (var i = 1; i < _count; i++)
        {
            ref readonly var key = ref _keys[_order[i]];
            main |= key.Main ^ one.Main;
            group |= key.Group ^ one.Group;
            part |= key.Part ^ one.Part;
        }

        Span<int> starts = stackalloc int[256];
        for (var digit = 0; digit < 24; digit++)
        {
            var shift = digit % 8 * 8;
            var word = digit / 8;
            if ((((word == 0 ? part : word == 1 ? group : main) >> shift) & 0xFF) == 0)
                continue;
            starts.Clear();
            for (var i = 0; i < _count; i++)
                starts[Digit(_keys[_order[i]], word, shift)]++;
            var sum = 0;
            for (var i = 0; i < 256; i++)
                (starts[i], sum) = (sum, sum + starts[i]);
            for (var i = 0; i < _count; i++)
            {
                var row = _order[i];
                _scratch[starts[Digit(_keys[row], word, shift)]++] = row;
            }

            (_order, _scratch) = (_scratch, _order);
        }

        static int Digit(in Key key, int word, int shift) => (int)(((word == 0 ? key.Part : word == 1 ? key.Group : key.Main) >> shift) & 0xFF);
    }

    private void Write(int from, int to)
    {
        var vertices = _frame.VerticesFrom(_firstVertex);
        var indices = _frame.IndicesFrom(_firstIndex);
        for (var i = from; i < to; i++)
        {
            ref readonly var row = ref _rows[_order[_first + i]];
            var place = row.Local ? Transform2D.Identity : (row.Layer == 0 ? _world : _screen) * row.Place;

            // The corners as CanvasPrimitives has them: (0,0) (0,1) (1,1) (1,0).
            var origin = place.TransformPoint(row.Target.Position);
            var across = place.X * row.Target.Size.X;
            var down = place.Y * row.Target.Size.Y;
            var at = i * 4;
            vertices[at] = new CanvasVertex(origin, row.Uv.Position, row.Color);
            vertices[at + 1] = new CanvasVertex(origin + down, row.Uv.Position + new Vector2(0f, row.Uv.Size.Y), row.Color);
            vertices[at + 2] = new CanvasVertex(origin + across + down, row.Uv.Position + row.Uv.Size, row.Color);
            vertices[at + 3] = new CanvasVertex(origin + across, row.Uv.Position + new Vector2(row.Uv.Size.X, 0f), row.Color);
            var vertex = (uint)(_firstVertex + at);
            var index = indices.Slice(i * 6, 6);
            (index[0], index[1], index[2], index[3], index[4], index[5]) = (vertex, vertex + 1, vertex + 2, vertex, vertex + 2, vertex + 3);
        }
    }
}

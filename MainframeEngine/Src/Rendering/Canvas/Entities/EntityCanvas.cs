using System.Numerics;
using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The <see cref="Sprite"/>s, <see cref="TileLayer"/>s, <see cref="Drawing"/>s, <see cref="ParticleEmitter2D"/>s and <see cref="TextLabel"/>s of a tree's entities on the canvas of its root viewport (ADRs 0362 to 0365). Each frame the job
/// workers go over the chunks and keep what is on the screen; a radix sort orders it; the workers write the vertices to where <see cref="CanvasFrame"/> has the nodes' too.
/// </summary>
internal sealed class EntityCanvas(World world) : IJobChunk
{
    private const int RowsPerSlice = 1024;
    private const int RowsForJobs = 2048; // fewer are done before a sleeping worker would have started
    private const float LeastAlpha = 0.007f; // as CanvasCuller

    private static readonly ProfilerMarker s_marker = new("Entity canvas", ProfilerCategory.Render);

    // What an entity has of them is drawn in this order.
    private readonly Query _tiles = world.Query<TileLayer, LocalTransform2D>();
    private readonly Query _sprites = world.Query<Sprite, LocalTransform2D>();
    private readonly Query _drawings = world.Query<Drawing, LocalTransform2D>();
    private readonly Query _emitters = world.Query<ParticleEmitter2D, LocalTransform2D>();
    private readonly Query _labels = world.QueryBuilder().With<TextLabel>().With<LocalTransform2D>().Without<LocalTransform>().Build();
    private readonly EntitySlots<CanvasLabel> _texts = new();
    private volatile bool _stale; // a drawing has to be drawn before it can be culled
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
    private int _rowsPerSlice;

    private struct Slice
    {
        public ChunkView Chunk;
        public int Start;
        public int Used;
        public Kind Kind;
    }

    private enum Kind : byte
    {
        Tiles, // a slice for each entity
        Sprite,
        Drawing,
        Particles,
        Label,
    }

    private struct Row
    {
        public CanvasDrawList? List; // of a drawing or a label; a sprite has a target and a region
        public int Vertex; // its first, in the frame
        public int Index;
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
        public CanvasTextureFilter Filter; // for the commands that repeat their texture
        public bool Local; // its shader moves the vertices
    }

    /// <summary>The order: layer, z and order; then the height and the entity whose part it is; then the place among the parts.</summary>
    private struct Key
    {
        public ulong Main;
        public ulong Group;
        public ulong Part;
    }

    /// <summary>Has the particles of the world's emitters; null for none.</summary>
    public ParticleEmitters2D? Particles { get; set; }

    /// <summary>What is on the screen in this frame.</summary>
    public int Count => _count;

    /// <summary>The layer and z of what is next to draw; false after the last.</summary>
    public bool TryPeek(out int layer, out int z)
    {
        (layer, z) = (0, 0);
        if (_next >= _count)
            return false;
        ref readonly var row = ref _rows[_order[_next]];
        (layer, z) = (row.Layer, row.Z);
        return true;
    }

    /// <summary>Whether something is on <paramref name="layer"/>.</summary>
    public bool Any(int layer) => NextLayer(layer - 1) == layer;

    /// <summary>The lowest layer above <paramref name="layer"/> that something is on; null for none.</summary>
    public int? NextLayer(int layer)
    {
        var (low, high) = (0, _count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_rows[_order[middle]].Layer > layer)
                high = middle;
            else
                low = middle + 1;
        }

        return low < _count ? _rows[_order[low]].Layer : null;
    }

    /// <summary>Finds what is on the screen, and its order.</summary>
    /// <param name="canvas">From layer 0 to the target's pixels.</param>
    /// <param name="screen">From the other layers to the target's pixels.</param>
    /// <param name="clip">What is seen, in the target's pixels.</param>
    /// <param name="jobs">The workers; null for the shared ones.</param>
    public void Gather(in Transform2D canvas, in Transform2D screen, Rect2 clip, JobScheduler? jobs = null)
    {
        (_count, _next) = (0, 0);
        if (_tiles.IsEmpty && _sprites.IsEmpty && _drawings.IsEmpty && _emitters.IsEmpty && _labels.IsEmpty && _texts.InUse == 0)
            return;
        using var scope = s_marker.Auto();
        (_world, _screen, _clip, _writes) = (canvas, screen, clip, false);
        PrepareLabels();
        var (slices, total) = (0, 0);
        TileSlices(ref slices, ref total);
        Slices(_sprites, Kind.Sprite, ref slices, ref total);
        Slices(_drawings, Kind.Drawing, ref slices, ref total);
        if (Particles is not null)
            Slices(_emitters, Kind.Particles, ref slices, ref total);
        Slices(_labels, Kind.Label, ref slices, ref total);
        if (_rows.Length < total)
        {
            var size = Math.Max(total, _rows.Length * 2);
            (_rows, _keys, _order, _scratch) = (new Row[size], new Key[size], new int[size], new int[size]);
        }

        _stale = false;
        Run(slices, total, jobs);
        if (_stale)
        {
            Redraw();
            Run(slices, total, jobs);
        }

        for (var i = 0; i < slices; i++)
        {
            for (var k = 0; k < _slices[i].Used; k++)
                _order[_count++] = _slices[i].Start + k;
        }

        Array.Clear(_slices, 0, slices); // they hold chunks
        Sort();
    }

    private void Slices(Query query, Kind kind, ref int slices, ref int total)
    {
        foreach (var chunk in query)
        {
            for (var first = 0; first < chunk.Count; first += RowsPerSlice)
            {
                if (slices == _slices.Length)
                    Array.Resize(ref _slices, slices * 2);
                var count = Math.Min(RowsPerSlice, chunk.Count - first);
                _slices[slices++] = new Slice { Chunk = chunk.Slice(first, count), Start = total, Kind = kind };
                total += count;
            }
        }
    }

    // Every chunk of a map's cells is a row, or as many as it has lines when they are sorted with what stands on them.
    private void TileSlices(ref int slices, ref int total)
    {
        foreach (var chunk in _tiles)
        {
            var layers = chunk.ReadColumn<TileLayer>();
            for (var i = 0; i < layers.Length; i++)
            {
                if (!layers[i].Visible || !(layers[i].Color.A >= LeastAlpha) || layers[i].Map.Value is not { } map)
                    continue;
                map.RebuildPendingChunks();
                if (slices == _slices.Length)
                    Array.Resize(ref _slices, slices * 2);
                _slices[slices++] = new Slice { Chunk = chunk.Slice(i, 1), Start = total, Kind = Kind.Tiles };
                total += map.SubItems.Count;
            }
        }
    }

    // On this thread, as it is the game's code.
    private void Redraw()
    {
        foreach (var chunk in _drawings)
        {
            foreach (ref readonly var drawing in chunk.ReadColumn<Drawing>())
                drawing.Picture.Value?.EnsureDrawn();
        }
    }

    // The glyphs of the labels whose text or style is another one. Fonts are of this thread.
    private void PrepareLabels()
    {
        _texts.Begin();
        var texts = world.LabelTexts;
        foreach (var chunk in _labels)
        {
            var labels = chunk.ReadColumn<TextLabel>();
            for (var i = 0; i < labels.Length; i++)
            {
                ref readonly var label = ref labels[i];
                if (!label.Visible || !(label.Color.A >= LeastAlpha))
                    continue;
                var entity = chunk.Entities[i];
                var slot = label.Slot;
                if (!_texts.Meet(slot, entity))
                    chunk.Column<TextLabel>()[i].Slot = slot = _texts.Give(entity, static () => new CanvasLabel());
                _texts[slot].Update(label.Text, texts.Count > 0 ? texts[entity] : null, label.Color, label.Style.Value ?? s_plain);
            }
        }

        _texts.TakeBack();
    }

    private static readonly LabelStyle s_plain = new();

    /// <summary>
    /// Draws what is next, up to the first that is on a layer above <paramref name="layer"/>, or on it with a z of at least <paramref name="z"/>.
    /// </summary>
    public void Append(CanvasFrame frame, int layer, int z, Vector4 modulate, in Transform2D canvas, List<CanvasLightRange>? lights, int lightBase, JobScheduler? jobs = null)
    {
        var first = _next;
        while (_next < _count && _rows[_order[_next]] is var row && (row.Layer < layer || (row.Layer == layer && row.Z < z)))
            _next++;
        if (_next == first)
            return;
        using var scope = s_marker.Auto();
        (_frame, _first, _length, _writes) = (frame, first, _next - first, true);
        var (vertices, indices) = (0, 0);
        for (var i = 0; i < _length; i++)
        {
            ref var row = ref _rows[_order[first + i]];
            (row.Vertex, row.Index) = (vertices, indices);
            vertices += row.List?.VertexCount ?? 4;
            indices += row.List?.IndexCount ?? 6;
        }

        (_firstVertex, _firstIndex) = frame.Reserve(vertices, indices, _length);

        // The batches, on this thread: what looks the same is one draw.
        var batches = frame.Batches;
        var before = default(Row);
        var beforeMask = 0u;
        var texture = default(Texture2D);
        var material = default(Material);
        var blend = CanvasBlendMode.Mix;
        var moved = false;
        var inverse = canvas.AffineInverse();
        var canvasTransform = canvas;
        for (var i = 0; i < _length; i++)
        {
            ref var row = ref _rows[_order[first + i]];
            var same = i > 0 && row.Material == before.Material;
            if (!same)
            {
                material = row.Material.Value;
                moved = material is ShaderMaterial { Shader.HasVertexFunction: true };
                blend = CanvasFrame.BlendOf(material);
            }

            var mask = lights is null ? 0u : i > 0 && row.LightMask == before.LightMask && row.Z == before.Z ? beforeMask : CanvasFrame.LightsOf(lights, lightBase, row.LightMask, row.Z);
            same &= !moved && mask == beforeMask;
            row.Local = moved;
            var model = moved ? inverse * (row.Layer == 0 ? _world : _screen) * row.Place : Transform2D.Identity;
            if (row.List is { } list)
            {
                foreach (ref readonly var command in list.Commands)
                {
                    var sampler = command.Tile ? CanvasFrame.SamplerFor(row.Filter, CanvasTextureRepeat.Enabled) : row.Sampler;
                    if (command.Particles is { } particles)
                    {
                        // Never merged: local particles go through the transform of the entity, the others are on the canvas already.
                        batches.Add(new CanvasBatch
                        {
                            FirstIndex = _firstIndex + row.Index,
                            Texture = command.Texture,
                            Sampler = sampler,
                            Primitive = CanvasPrimitive.Triangles,
                            Material = material,
                            Blend = blend,
                            CanvasModulate = modulate,
                            Model = (particles.CanvasFlags & ParticleGpuEmitter.CanvasLocal) != 0 ? inverse * (row.Layer == 0 ? _world : _screen) * row.Place : Transform2D.Identity,
                            CanvasTransform = canvas,
                            LocalVertices = true,
                            LightMask = mask,
                            Particles = particles,
                            Modulate = row.Color,
                        });
                        same = false;
                        continue;
                    }

                    var joins = same && System.Runtime.InteropServices.CollectionsMarshal.AsSpan(batches)[^1] is { Particles: null } last
                        && ReferenceEquals(last.Texture, command.Texture) && last.Sampler == sampler && last.Primitive == command.Primitive;
                    Draw(command.Texture, sampler, command.Primitive, row.Index + command.FirstIndex, command.IndexCount, joins, model, mask);
                    same = !moved;
                }
            }
            else
            {
                if (i == 0 || row.Texture != before.Texture || before.List is not null)
                    texture = row.Texture.Value;
                var joins = same && before.List is null && row.Texture == before.Texture && row.Sampler == before.Sampler;
                Draw(texture, row.Sampler, CanvasPrimitive.Triangles, row.Index, 6, joins, model, mask);
            }

            before = row;
            beforeMask = mask;
        }

        // Rows of tiles have up to thousands of vertices, sprites four.
        _rowsPerSlice = Math.Max(1, (int)(4L * RowsPerSlice * _length / Math.Max(1, vertices)));
        Run((_length + _rowsPerSlice - 1) / _rowsPerSlice, vertices / 4, jobs);
        _frame = null!;

        void Draw(Texture2D? texture, CanvasSampler sampler, CanvasPrimitive primitive, int index, int count, bool joins, in Transform2D model, uint mask)
        {
            if (joins)
            {
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(batches)[^1].IndexCount += count;
                return;
            }

            batches.Add(new CanvasBatch
            {
                FirstIndex = _firstIndex + index,
                IndexCount = count,
                Texture = texture,
                Sampler = sampler,
                Primitive = primitive,
                Material = material,
                Blend = blend,
                CanvasModulate = modulate,
                Model = model,
                CanvasTransform = moved ? canvasTransform : Transform2D.Identity,
                LocalVertices = moved,
                LightMask = mask,
            });
        }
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
            Write(chunk * _rowsPerSlice, Math.Min(_length, (chunk + 1) * _rowsPerSlice));
        else
            Find(ref _slices[chunk]);
    }

    private void Find(ref Slice slice)
    {
        if (slice.Kind == Kind.Tiles)
        {
            FindTiles(ref slice);
            return;
        }

        if (slice.Kind != Kind.Sprite)
        {
            FindLists(ref slice);
            return;
        }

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
                Color = sprite.Color,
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

    private void FindTiles(ref Slice slice)
    {
        var chunk = slice.Chunk;
        ref readonly var layer = ref chunk.ReadColumn<TileLayer>()[0];
        var map = layer.Map.Value!;
        var place = chunk.Has<GlobalTransform2D>() ? chunk.ReadColumn<GlobalTransform2D>()[0].Value : GlobalTransform2D.From(chunk.ReadColumn<LocalTransform2D>()[0]).Value;
        var order = chunk.Has<DrawOrder>() ? chunk.ReadColumn<DrawOrder>()[0] : default;
        var look = chunk.Has<CanvasLook>() ? chunk.ReadColumn<CanvasLook>()[0] : new CanvasLook();
        if (map.YSortEnabled)
            order.Sort = DepthSort.ByY;
        var z = order.Z;
        var toScreen = order.Layer == 0 ? _world : _screen;
        var subs = map.SubItems;
        var used = slice.Start;
        for (var i = 0; i < subs.Count; i++)
        {
            var at = place * subs[i].Transform;
            if (subs[i].DrawList.IsEmpty || !_clip.Intersects(subs[i].DrawList.Bounds.Transformed(toScreen * at), includeBorders: true))
                continue;
            order.Z = z + subs[i].ZOffset;
            _keys[used] = KeyOf(chunk.Entities[0], order, at.Origin.Y); // the sort leaves those with the same key in this order
            _rows[used++] = new Row
            {
                List = subs[i].DrawList,
                Place = at,
                Color = layer.Color,
                Material = look.Material,
                LightMask = look.LightMask,
                Layer = Math.Clamp(order.Layer, -512, 511),
                Z = Math.Clamp(order.Z, CanvasCuller.ZMin, CanvasCuller.ZMax),
                Sampler = CanvasFrame.SamplerFor(look.Filter, look.Repeat),
                Filter = look.Filter,
            };
        }

        slice.Used = used - slice.Start;
    }

    private void FindLists(ref Slice slice)
    {
        var chunk = slice.Chunk;
        var drawings = slice.Kind == Kind.Drawing ? chunk.ReadColumn<Drawing>() : default;
        var emitters = slice.Kind == Kind.Particles ? chunk.ReadColumn<ParticleEmitter2D>() : default;
        var labels = slice.Kind == Kind.Label ? chunk.ReadColumn<TextLabel>() : default;
        var places = chunk.Has<GlobalTransform2D>() ? chunk.ReadColumn<GlobalTransform2D>() : default;
        var locals = places.IsEmpty ? chunk.ReadColumn<LocalTransform2D>() : default;
        var orders = chunk.Has<DrawOrder>() ? chunk.ReadColumn<DrawOrder>() : default;
        var looks = chunk.Has<CanvasLook>() ? chunk.ReadColumn<CanvasLook>() : default;
        var plain = new CanvasLook();
        var used = slice.Start;
        for (var i = 0; i < chunk.Count; i++)
        {
            Vector4 color;
            CanvasDrawList list;
            var onCanvas = false; // the list is where it is drawn
            if (!emitters.IsEmpty)
            {
                ref readonly var emitter = ref emitters[i];
                if (!emitter.Visible || !(emitter.Color.A >= LeastAlpha) || Particles!.ListOf(emitter.Slot, chunk.Entities[i], out var local) is not { } particles)
                    continue;
                (color, list, onCanvas) = (emitter.Color, particles, !local);
            }
            else if (labels.IsEmpty)
            {
                ref readonly var drawing = ref drawings[i];
                if (!drawing.Visible || !(drawing.Color.A >= LeastAlpha) || drawing.Picture.Value is not { } picture)
                    continue;
                if (picture.IsStale)
                {
                    _stale = true;
                    continue;
                }

                (color, list) = (drawing.Color, picture.List);
            }
            else
            {
                ref readonly var label = ref labels[i];
                if (!label.Visible || !(label.Color.A >= LeastAlpha))
                    continue;
                (color, list) = (new Vector4(1f, 1f, 1f, label.Color.A), _texts[label.Slot].List);
            }

            if (list.IsEmpty)
                continue;
            var order = orders.IsEmpty ? default : orders[i];
            var place = places.IsEmpty ? GlobalTransform2D.From(locals[i]).Value : places[i].Value;
            var y = place.Origin.Y;
            if (onCanvas)
                place = Transform2D.Identity;
            if (!_clip.Intersects(list.Bounds.Transformed((order.Layer == 0 ? _world : _screen) * place), includeBorders: true))
                continue;
            ref readonly var look = ref (looks.IsEmpty ? ref plain : ref looks[i]);
            _keys[used] = KeyOf(chunk.Entities[i], order, y);
            _rows[used++] = new Row
            {
                List = list,
                Place = place,
                Color = color,
                Material = look.Material,
                LightMask = look.LightMask,
                Layer = Math.Clamp(order.Layer, -512, 511),
                Z = Math.Clamp(order.Z, CanvasCuller.ZMin, CanvasCuller.ZMax),
                Sampler = CanvasFrame.SamplerFor(look.Filter, look.Repeat),
                Filter = look.Filter,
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

            if (row.List is { } list)
            {
                var into = vertices.Slice(row.Vertex, list.VertexCount);
                for (var v = 0; v < into.Length; v++)
                {
                    ref readonly var corner = ref list.Vertices[v];
                    into[v] = new CanvasVertex(place.TransformPoint(corner.Position), corner.Uv, corner.Color * row.Color);
                }

                var source = list.Indices;
                var numbers = indices.Slice(row.Index, source.Length);
                for (var v = 0; v < numbers.Length; v++)
                    numbers[v] = source[v] + (uint)(_firstVertex + row.Vertex);
                continue;
            }

            // The corners as CanvasPrimitives has them: (0,0) (0,1) (1,1) (1,0).
            var origin = place.TransformPoint(row.Target.Position);
            var across = place.X * row.Target.Size.X;
            var down = place.Y * row.Target.Size.Y;
            var at = row.Vertex;
            vertices[at] = new CanvasVertex(origin, row.Uv.Position, row.Color);
            vertices[at + 1] = new CanvasVertex(origin + down, row.Uv.Position + new Vector2(0f, row.Uv.Size.Y), row.Color);
            vertices[at + 2] = new CanvasVertex(origin + across + down, row.Uv.Position + row.Uv.Size, row.Color);
            vertices[at + 3] = new CanvasVertex(origin + across, row.Uv.Position + new Vector2(row.Uv.Size.X, 0f), row.Color);
            var vertex = (uint)(_firstVertex + at);
            var index = indices.Slice(row.Index, 6);
            (index[0], index[1], index[2], index[3], index[4], index[5]) = (vertex, vertex + 1, vertex + 2, vertex, vertex + 2, vertex + 3);
        }
    }
}

using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using Color = System.Drawing.Color;

/// <summary>
/// #361, #362: 300 instances of every kind under 20 groups, a few of them changed at random each frame (transforms, visibility,
/// parents, meshes, materials, ranges, bounds, leaving and entering the tree). Every frame it prepares two views of the
/// world, one culled in batches from the render world's columns and one by asking every node, and fails when the instances
/// they draw differ, in the view or in one of four shadow passes.
/// </summary>
public sealed class RenderExtractionScene(HostOptions host) : RenderTestGame(host)
{
    private const int GroupCount = 20;
    private const int NodeCount = 300;

    private readonly Random _random = new(361);
    private readonly List<Node3D> _groups = [];
    private readonly List<GeometryInstance3D> _nodes = [];
    private readonly List<(GeometryInstance3D Node, Node3D Parent)> _outside = [];
    private readonly MeshViewDraws _fromColumns = new();
    private readonly MeshViewDraws _fromNodes = new();
    private Mesh[] _meshes = [];
    private ArrayMesh _changing = null!;
    private StandardMaterial3D[] _materials = [];
    private Camera3D _camera = null!;
    private int _failures;
    private int _drawn, _batched, _casters, _culled;

    /// <summary>A game's node with a range of its own: only its lower half of the ground draws.</summary>
    private sealed class GameMesh : MeshInstance3D
    {
        public override bool IsInVisibilityRange(Vector3 cameraPosition, in Aabb worldBounds) => worldBounds.Center.X < 0f;
    }

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(RenderExtractionScene) };
        _camera = new Camera3D { Name = "Camera", Position = new Vector3(0, 6f, 14f), Far = 80f };
        _camera.LookAt(Vector3.Zero);
        scene.AddChild(_camera);
        var sun = new DirectionalLight3D { Name = "Sun", Position = new Vector3(0, 10, 0) };
        sun.LookAt(new Vector3(3, 0, 2));
        scene.AddChild(sun);

        _materials =
        [
            new StandardMaterial3D { AlbedoColor = Color.IndianRed },
            new StandardMaterial3D { AlbedoColor = Color.FromArgb(120, 90, 140, 220), Transparency = AlphaMode.Blend },
            new StandardMaterial3D { AlbedoColor = Color.SeaGreen, NextPass = new StandardMaterial3D { AlbedoColor = Color.White } },
        ];
        _changing = new ArrayMesh();
        _changing.AddSurface(new BoxMesh().GetSurface(0));
        var levels = new SphereMesh { RadialSegments = 32, Rings = 16 }.GetSurface(0);
        levels.Lods = [new MeshLod(0.02f, new SphereMesh { RadialSegments = 8, Rings = 4 }.GetSurface(0))];
        var sphere = new ArrayMesh();
        sphere.AddSurface(levels);
        _meshes = [new BoxMesh(), sphere, _changing, new ArrayMesh()]; // the last one has nothing to draw

        for (var i = 0; i < GroupCount; i++)
        {
            var group = new Node3D { Name = $"Group{i}", Position = RandomPosition() * 0.5f };
            _groups.Add(group);
            scene.AddChild(group);
        }

        for (var i = 0; i < NodeCount; i++)
        {
            GeometryInstance3D node = (i % 10) switch
            {
                7 => new GameMesh { Mesh = _meshes[i % _meshes.Length] },
                8 => new Label3D { Text = $"{i}", Billboard = BillboardMode.Enabled },
                9 => new MultiMeshInstance3D { Multimesh = Several() },
                _ => new MeshInstance3D { Mesh = _meshes[i % _meshes.Length] },
            };
            node.Name = $"Node{i}";
            node.Position = RandomPosition();
            _nodes.Add(node);
            _groups[i % GroupCount].AddChild(node);
        }

        Tree.ChangeScene(scene);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (gameTime.FrameCount < 2 || Servers.Render is not { Meshes: { } meshes } || _failures > 5)
            return;
        for (var i = 0; i < 12; i++)
            ChangeSomething();

        var world = Tree.Root.World3D;
        var camera = _camera.SyncRenderCamera(16f / 9f);
        meshes.BeginPreparation();
        meshes.Prepare(_fromColumns, world, camera, collectCasters: true, 270);
        var columns = meshes.Stats;
        meshes.BeginPreparation();
        meshes.AsksEveryNode = true;
        meshes.Prepare(_fromNodes, world, camera, collectCasters: true, 270);
        meshes.AsksEveryNode = false;

        var frame = gameTime.FrameCount;
        Compare(frame, "opaque", Draws(_fromColumns, _fromColumns.Opaque), Draws(_fromNodes, _fromNodes.Opaque));
        Compare(frame, "transparent", Draws(_fromColumns, _fromColumns.Transparent), Draws(_fromNodes, _fromNodes.Transparent));
        foreach (var pass in Passes())
            Compare(frame, $"casters of pass {pass.Index}", Casters(meshes, _fromColumns, pass), Casters(meshes, _fromNodes, pass));
        if (_fromColumns.CasterCount + _fromColumns.Casters.Count != _fromNodes.Casters.Count)
            Report($"frame {frame}: {_fromColumns.CasterCount} + {_fromColumns.Casters.Count} casters against {_fromNodes.Casters.Count}");
        if (_fromColumns.CasterBounds != _fromNodes.CasterBounds)
            Report($"frame {frame}: caster bounds {_fromColumns.CasterBounds} against {_fromNodes.CasterBounds}");
        var nodes = meshes.Stats;
        if ((columns.Instances, columns.Culled, columns.OutOfRange) != (nodes.Instances, nodes.Culled, nodes.OutOfRange))
            Report($"frame {frame}: {columns.Instances}/{columns.Culled}/{columns.OutOfRange} instances/culled/out of range against {nodes.Instances}/{nodes.Culled}/{nodes.OutOfRange}");

        _drawn += _fromNodes.Opaque.Count + _fromNodes.Transparent.Count;
        _batched += _fromColumns.InstanceCount - _fromColumns.Opaque.Count;
        _casters += _fromColumns.CasterCount;
        _culled += nodes.Culled;
        if (frame == 200 && (_drawn == 0 || _batched <= 0 || _casters == 0 || _culled == 0))
            Fail($"the scene tests nothing: {_drawn} draws, {_batched} saved by batches, {_casters} casters, {_culled} culled");
    }

    private void ChangeSomething()
    {
        var node = _nodes[_random.Next(_nodes.Count)];
        var group = _groups[_random.Next(_groups.Count)];
        switch (_random.Next(20))
        {
            case 0 or 1: node.Position = RandomPosition(); break;
            case 2: node.Scale = new Vector3(_random.NextSingle() < 0.5f ? -1f : 1f, 1f, 0.5f + _random.NextSingle()); break;
            case 3: group.Position = RandomPosition() * 0.5f; break;
            case 4: node.Visible = !node.Visible; break;
            case 5: group.Visible = _random.NextSingle() < 0.8f; break;
            case 6 when node is MeshInstance3D mesh: mesh.Mesh = _random.Next(6) == 0 ? null : _meshes[_random.Next(_meshes.Length)]; break;
            case 7: node.MaterialOverride = _random.Next(3) == 0 ? null : _materials[_random.Next(_materials.Length)]; break;
            case 8: node.MaterialOverlay = _random.Next(2) == 0 ? null : _materials[1]; break;
            case 9: node.LodBias = 0.05f + _random.NextSingle() * 2f; break;
            case 10: node.VisibilityRangeEnd = _random.Next(2) * 12f; break;
            case 11: node.VisibilityRangeBegin = _random.Next(2) * 8f; break;
            case 12:
                node.VisibilityRangeFadeMode = (VisibilityRangeFadeMode)_random.Next(2);
                node.VisibilityRangeEndMargin = _random.Next(5);
                break;
            case 13: node.CustomAabb = _random.Next(2) == 0 ? null : new Aabb(new Vector3(-2f), new Vector3(2f)); break;
            case 14: node.CastShadows = !node.CastShadows; break;
            case 15: node.ShadowCasterLod = (ShadowCasterLod)_random.Next(3); break;
            case 16: // the mesh itself changes under every node that shows it
                _changing.ClearSurfaces();
                _changing.AddSurface(new BoxMesh { Size = new Vector3(0.5f + _random.NextSingle() * 2f) }.GetSurface(0));
                break;
            case 17: _changing.GetSurface(0).Material = _materials[_random.Next(_materials.Length)]; break;
            case 18: // leave the tree, and come back later at the end of the order
                if (node.IsInsideTree)
                {
                    var parent = (Node3D)node.Parent!;
                    parent.RemoveChild(node);
                    _outside.Add((node, parent));
                }

                break;
            case 19 when _outside.Count > 0:
                var (back, home) = _outside[0];
                _outside.RemoveAt(0);
                home.AddChild(back);
                break;
        }
    }

    private void Compare(ulong frame, string list, List<string> columns, List<string> nodes)
    {
        if (columns.SequenceEqual(nodes))
            return;
        Report($"frame {frame}, {list}: {columns.Count} from the columns, {nodes.Count} from the nodes; only from the columns: "
            + $"{string.Join(" | ", columns.Except(nodes).Take(3))}; only from the nodes: {string.Join(" | ", nodes.Except(columns).Take(3))}");
    }

    private void Report(string failure)
    {
        _failures++;
        Fail(failure);
    }

    // A fine and a coarse pass over everything, one over a part of the scene, and a light with a range.
    private static ShadowPass[] Passes()
    {
        static ShadowPass Pass(int index, float size, bool coarse, float range = 0f)
        {
            var light = new Vector3(4f, 20f, 3f);
            var projection = Matrix4x4.CreateLookAt(light, new Vector3(4f, 0f, 2f), Vector3.UnitY)
                * Matrix4x4.CreateOrthographicOffCenter(-size, size, -size, size, 60f, -60f); // reversed depth
            return new ShadowPass { Index = index, Coarse = coarse, ViewProjection = projection, Frustum = new Frustum(projection), LightPosition = light, LightRange = range };
        }

        return [Pass(0, 200f, coarse: false), Pass(1, 200f, coarse: true), Pass(2, 9f, coarse: false), Pass(3, 200f, coarse: false, range: 22f)];
    }

    // One line per instance, as sorted text: equal keys keep no order in a draw list, and batches none of their own.
    private static List<string> Draws(MeshViewDraws view, DrawList<MeshDrawItem> list)
    {
        var lines = new List<string>();
        for (var i = 0; i < list.Count; i++)
        {
            ref var item = ref list[i];
            for (var k = item.First; k < item.First + item.Count; k++)
            {
                var (node, model, objectId) = view.InstanceAt(k);
                lines.Add($"{list.KeyAt(i):x16} {node.Name} {objectId} mesh {item.Mesh.Id} material {item.Material.Id} "
                    + $"surface {item.Surface} lod {item.Lod} extra {item.Extra} mirrored {item.Mirrored} fade {item.Fades} {item.Fade} x{item.InstanceCount} "
                    + $"decals {view.Instances[k].DecalMask} {model}");
            }
        }

        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    // What one shadow pass draws of the view's casters: its own list, and those culled from the columns.
    private static unsafe List<string> Casters(MeshRenderer meshes, MeshViewDraws view, in ShadowPass pass)
    {
        var lines = new List<string>();
        var mask = pass.Coarse ? MeshRenderer.CoarsePasses : MeshRenderer.FinePasses;
        for (var i = 0; i < view.Casters.Count; i++)
        {
            ref var item = ref view.Casters[i];
            if ((item.Passes & mask) != 0 && pass.Frustum.Intersects(item.Bounds)
                && (pass.LightRange <= 0f || MeshRenderer.SphereIntersects(item.Bounds, pass.LightPosition, pass.LightRange)))
                lines.Add($"{view.Casters.KeyAt(i):x16} {item.Node.ObjectId} mesh {item.Mesh.Id} surface {item.Surface} lod {item.Lod} "
                    + $"fade {item.Fades} {item.Fade} x{item.InstanceCount} {item.Model}");
        }

        if (view.CasterCount > 0)
        {
            var culling = meshes.Culling;
            culling.CullCasters(view.World!, view.Lens, pass, view.CasterWorldVersion == view.World!.Version ? view.CasterSlices : null);
            for (var i = 0; i < culling.Batches.Length; i++)
                if (culling.Batches[i].Count > 0)
                    culling.Order(i, Key(meshes, culling.Batches[i]));
            var order = culling.AssignOrdered(out var count);
            var instances = new MeshInstanceData[count];
            fixed (MeshInstanceData* target = instances)
                culling.PlaceCasters(target);
            foreach (var index in order)
            {
                var batch = culling.Batches[index];
                var set = meshes.SetAt(batch.Set);
                foreach (var instance in instances.AsSpan(batch.First, batch.Count))
                    lines.Add($"{Key(meshes, batch):x16} {instance.ObjectId} mesh {set.Mesh.Id} surface {set.Casters[batch.Draw].Surface} lod {batch.Lod} "
                        + $"fade {false} {default(Vector2)} x0 {instance.Model}");
            }

            culling.Release();
        }

        lines.Sort(StringComparer.Ordinal);
        return lines;

        static ulong Key(MeshRenderer meshes, in RenderBatch batch)
        {
            var set = meshes.SetAt(batch.Set);
            var draw = set.Casters[batch.Draw];
            var cutout = draw.Material.State.Alpha == AlphaMode.Cutout ? draw.Material.Id : 0;
            return MeshRenderer.CasterKey(draw.Material.State.EffectiveCull, set.Mirrored, cutout, set.Mesh.Id, draw.Surface, batch.Lod);
        }
    }

    private Vector3 RandomPosition() => new((_random.NextSingle() - 0.5f) * 40f, _random.NextSingle() * 3f, (_random.NextSingle() - 0.5f) * 40f);

    private static MultiMesh Several()
    {
        var several = new MultiMesh { Mesh = new BoxMesh { Size = new Vector3(0.3f) }, InstanceCount = 4 };
        for (var i = 0; i < 4; i++)
            several.SetInstanceTransform(i, new Transform3D(Basis.Identity, new Vector3(i, 0, 0)));
        return several;
    }

    protected override void DisposeScene()
    {
        foreach (var (node, _) in _outside)
            node.Dispose();
    }
}

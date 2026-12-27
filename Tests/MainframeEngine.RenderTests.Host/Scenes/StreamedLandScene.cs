using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Trees;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>
/// A walk to and fro over a generated land (<see cref="TerrainWorld"/>) whose tiles, with their trees, trunks, rivers and grass, are read by workers and come in and go all the time.
/// </summary>
public sealed class StreamedLandScene(HostOptions host) : RenderTestGame(host)
{
    private const int Tile = 64;
    private const int FramesPerTile = 30; // the walk stands still between two tiles, so that every run has the same ones
    private static readonly int[] s_walk = [-2, -1, 0, 1, 2, 1, 0, -1];

    private TerrainWorld _land = null!;
    private Entity _camera;
    private int _entered;
    private EventCursor<CellStreamed> _cells = null!;

    protected override void LoadScene()
    {
        World.SetResource(new SceneEnvironment { AmbientEnergy = 0.5f });
        World.Spawn(new LocalTransform(new Vector3(0f, 10f, 0f), Quaternion.CreateFromYawPitchRoll(0.5f, -1f, 0f)), new DirectionalLightSource());
        _land = new TerrainWorld
        {
            SizeMeters = 512,
            TileMeters = Tile,
            Recipe = new TerrainRecipe
            {
                Seed = 3,
                Steps = [new HillShape { WidthMeters = 260f, HeightMeters = 40f, Octaves = 3 }, new RiversAndLakes { SourceArea = 5_000f, Rivers = 20, LakeMeters = 8f }],
                Surfaces = [new SurfaceRule(), new SurfaceRule { Layer = 1, Slope = new Vector2(15f, 25f) }],
            },
            Material = new TerrainSplatMaterial3D { LayerTextureSize = 4, Layers = [new TerrainLayer { Name = "Grass" }, new TerrainLayer { Name = "Rock" }] },
            FoliageTypes = [new FoliageType { Mesh = new BoxMesh { Size = new Vector3(0.05f, 0.3f, 0.05f) }, Material = new StandardMaterial3D(), Density = 1f, CullDistance = 24f, ThinBand = 8f, Subdivisions = 2 }],
        };
        _land.MakeMap();
        var species = new TreeSpecies { Preset = "Pine Small", Style = TreeStyle.LowPoly, Seeds = [1, 2, 3] };
        _land.Populate = tile =>
        {
            var trees = new TreePlacement[100];
            for (var i = 0; i < trees.Length; i++)
            {
                var (x, z) = ((i % 10 + 0.5f) * Tile / 10f, (i / 10 + 0.5f) * Tile / 10f);
                trees[i] = new TreePlacement(new Vector3(x, tile.HeightAt(x, z), z), i, 1f, 0);
            }

            var places = tile.Own(new TreePlacements([species], trees));
            tile.World.Add(tile.Spawn(LocalTransform.Identity), new Forest(ResourceHandle.Of(places)) { ChunkSize = 16f });
        };

        _cells = World.ReadEvents<CellStreamed>();
        World.Spawn(new StreamedWorld(ResourceHandle.Of(new StreamedCells { Land = _land })));
        _camera = World.Spawn(new LocalTransform(PlaceOf(0)), new CameraView { Fov = 60f, Far = 200f }, new StreamingSource { Radius = 40f, Ahead = 10f });
    }

    private Vector3 PlaceOf(int step)
    {
        var x = s_walk[step % s_walk.Length] * Tile;
        return new Vector3(x, _land.HeightAt(x, 0.0) + 2f, 0f);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var frame = (int)gameTime.FrameCount;
        foreach (ref readonly var cell in _cells.Read())
            _entered += cell.IsLoaded ? 1 : 0;
        if (World.Streaming.LoadingCells > 0)
            Thread.Sleep(20); // empty frames would be over before the workers are done
        if (frame % FramesPerTile == 0)
            World.Get<LocalTransform>(_camera).Translation = PlaceOf(frame / FramesPerTile);
        if (frame == Host.AllocationWarmupFrames)
            _entered = 0;
    }

    protected override void DisposeScene()
    {
        if (_entered < Host.AllocationMeasuredFrames / FramesPerTile)
            Fail($"{_entered} tiles came while allocations were counted: the walk does not stream");
    }
}

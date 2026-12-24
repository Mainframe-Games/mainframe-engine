using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Scale;

using Color = System.Drawing.Color;

/// <summary>Builds the city of a <see cref="CityPlan"/>: every wall, roof, tree and lamp is an entity of its own.</summary>
internal static class City
{
    public const float BlockSize = 100f;

    private const float Module = 4f; // a wall's width
    private const float Floor = 3f;
    private const int Modules = 5; // along each side of a building

    /// <summary>What the pieces share: few meshes and materials, as in a real city kit.</summary>
    private sealed class Kit
    {
        public readonly ResourceHandle<Mesh> Ground = Box(80f, 0.2f, 80f);
        public readonly ResourceHandle<Mesh> Wall = Box(Module, Floor, 0.3f);
        public readonly ResourceHandle<Mesh> Shop = Box(Module, Floor, 0.6f);
        public readonly ResourceHandle<Mesh> Roof = Box(Module * Modules, 0.4f, Module * Modules);
        public readonly ResourceHandle<Mesh> Trunk = Box(0.4f, 3f, 0.4f);
        public readonly ResourceHandle<Mesh> Lamp = Box(0.2f, 5f, 0.2f);
        public readonly ResourceHandle<Mesh> Bench = Box(2f, 0.5f, 0.6f);
        public readonly ResourceHandle<Mesh> Person = Box(0.5f, 1.8f, 0.4f);
        public readonly ResourceHandle<Mesh> Crown = Crowns();
        public readonly ResourceHandle<Material>[] Facades = [Paint(Color.IndianRed), Paint(Color.Tan), Paint(Color.LightSteelBlue), Paint(Color.Gainsboro), Paint(Color.DarkSalmon)];
        public readonly ResourceHandle<Material> Stone = Paint(Color.Gray);
        public readonly ResourceHandle<Material> Wood = Paint(Color.SaddleBrown);
        public readonly ResourceHandle<Material> Leaves = Paint(Color.SeaGreen);
        public readonly ResourceHandle<Material>[] Clothes = [Paint(Color.SteelBlue), Paint(Color.Goldenrod), Paint(Color.Firebrick)];

        private static ResourceHandle<Mesh> Box(float x, float y, float z) => ResourceHandle.Of<Mesh>(new BoxMesh { Size = new Vector3(x, y, z) });

        private static ResourceHandle<Material> Paint(Color color) => ResourceHandle.Of<Material>(new StandardMaterial3D { AlbedoColor = color });

        private static ResourceHandle<Mesh> Crowns()
        {
            var surface = new SphereMesh { Radius = 1.8f, Height = 3.6f, RadialSegments = 24, Rings = 12 }.GetSurface(0);
            surface.Lods =
            [
                new MeshLod(0.05f, new SphereMesh { Radius = 1.8f, Height = 3.6f, RadialSegments = 10, Rings = 5 }.GetSurface(0)),
                new MeshLod(0.2f, new SphereMesh { Radius = 1.8f, Height = 3.6f, RadialSegments = 5, Rings = 3 }.GetSurface(0)),
            ];
            var mesh = new ArrayMesh();
            mesh.AddSurface(surface);
            return ResourceHandle.Of<Mesh>(mesh);
        }
    }

    public static void Build(World world)
    {
        if (world.Resource<SceneEntities>().Find("city") is not { IsNull: false } entity)
            return;
        var plan = world.Get<CityPlan>(entity);
        if (plan.CellSize > 0f)
            Stream(world, plan);
        else
            Build(world, plan);
    }

    // As cells in files, made in the first run (docs/engine/world-streaming.md): only what is near the camera is in memory.
    private static void Stream(World world, CityPlan plan)
    {
        var path = $"Assets/Worlds/city_{plan.Blocks}x{plan.BlocksAcross}_{plan.PiecesPerBlock}_{plan.CellSize:0}.mfres";
        if (!ResourceLoader.Exists(path))
        {
            Log.Info($"[Scale] Writing the city to '{path}'.");
            using var city = new World();
            Build(city, plan);
            StreamedCells.Split(city, path, plan.CellSize);
        }

        world.Spawn(new StreamedWorld(ResourceHandle.Of(ResourceLoader.Load<StreamedCells>(path))));
    }

    private static void Build(World world, CityPlan plan)
    {
        var kit = new Kit();
        var random = new Random(454); // the city is the same in every run
        var half = (plan.Blocks - 1) * BlockSize / 2f;
        var across = plan.BlocksAcross > 0 ? plan.BlocksAcross : plan.Blocks;
        for (var x = 0; x < across; x++)
            for (var z = 0; z < plan.Blocks; z++)
                Block(world, kit, random, new Vector3(x * BlockSize - (across - 1) * BlockSize / 2f, 0f, z * BlockSize - half), plan.PiecesPerBlock);

        for (var i = 0; i < plan.Pedestrians; i++)
        {
            var center = new Vector2(random.Next(plan.Blocks), random.Next(plan.Blocks)) * BlockSize - new Vector2(half);
            var side = 36f + random.NextSingle() * 4f;
            world.Spawn(new LocalTransform(new Vector3(center.X, 1f, center.Y)),
                new Pedestrian { Center = center, HalfSide = side, Distance = random.NextSingle() * side * 8f, Speed = 0.8f + random.NextSingle() },
                new MeshInstance(kit.Person, Pick(random, kit.Clothes)));
        }
    }

    // Four buildings of three to five floors each, and trees, lamps and benches for what is left of the pieces.
    private static void Block(World world, Kit kit, Random random, Vector3 center, int pieces)
    {
        Piece(world, center, 0f, kit.Ground, kit.Stone);
        pieces--;
        for (var lot = 0; lot < 4; lot++)
        {
            var corner = center + new Vector3(lot % 2 == 0 ? -18f : 18f, 0f, lot < 2 ? -18f : 18f);
            var facade = Pick(random, kit.Facades);
            var floors = Math.Min(3 + random.Next(3), (pieces - 1) / (Modules * 4));
            for (var floor = 0; floor < floors; floor++)
                for (var side = 0; side < 4; side++)
                    for (var module = 0; module < Modules; module++)
                    {
                        var turn = side * MathF.PI / 2f;
                        var place = new Vector3((module - (Modules - 1) / 2f) * Module, floor * Floor + Floor / 2f, Module * Modules / 2f);
                        Piece(world, corner + Vector3.Transform(place, Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn)), turn, floor == 0 ? kit.Shop : kit.Wall, facade);
                        pieces--;
                    }

            if (floors > 0)
            {
                Piece(world, corner + new Vector3(0f, floors * Floor, 0f), 0f, kit.Roof, kit.Stone);
                pieces--;
            }
        }

        while (pieces > 0)
        {
            var place = center + new Vector3((random.Next(2) * 2 - 1) * (33f + random.NextSingle() * 2f), 0f, (random.NextSingle() - 0.5f) * 70f);
            switch (random.Next(4))
            {
                case 0:
                    Piece(world, place + new Vector3(0f, 2.5f, 0f), 0f, kit.Lamp, kit.Stone);
                    break;
                case 1:
                    Piece(world, place + new Vector3(0f, 0.35f, 0f), MathF.PI / 2f, kit.Bench, kit.Wood);
                    break;
                default:
                    Piece(world, place + new Vector3(0f, 1.5f, 0f), 0f, kit.Trunk, kit.Wood);
                    if (--pieces > 0)
                        Piece(world, place + new Vector3(0f, 4.2f, 0f), 0f, kit.Crown, kit.Leaves);
                    break;
            }

            pieces--;
        }
    }

    private static void Piece(World world, Vector3 place, float turn, ResourceHandle<Mesh> mesh, ResourceHandle<Material> material) =>
        world.Spawn(new LocalTransform(place, Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn)), new MeshInstance(mesh, material));

    private static ResourceHandle<Material> Pick(Random random, ResourceHandle<Material>[] from) => from[random.Next(from.Length)];
}

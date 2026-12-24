using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Trees;

namespace MainframeEngine;

/// <content>What a bake sees of a world of entities.</content>
internal sealed partial class ProbeBakeSceneBuilder
{
    /// <summary>
    /// Adds the entities of <paramref name="world"/> that a bake traces: the first terrain when there is none yet, trees, forests, and meshes and multimeshes that are
    /// <see cref="GIMode.Static"/>, except those with a skeleton. The sun and the environment are the world's when the nodes had none.
    /// </summary>
    /// <remarks>Entities are in no order that would be the same in the next run, so what is hashed goes by where it is.</remarks>
    /// <param name="world">The world, with its transforms worked out.</param>
    /// <param name="origin">The cell that positions are relative to.</param>
    public void AddWorld(World world, WorldCell origin)
    {
        ArgumentNullException.ThrowIfNull(world);
        FindSun(world, origin);
        if (world.HasResource<SceneEnvironment>())
            _environment ??= world.Resource<SceneEnvironment>();
        FindSky();

        var found = new List<EntityInput>();
        foreach (var chunk in world.Query<Terrain, LocalTransform>())
        {
            var rows = chunk.ReadColumn<Terrain>();
            for (var i = 0; i < rows.Length; i++)
            {
                if (rows[i] is { Visible: true, Data.Value: { } data })
                    found.Add(new EntityInput(chunk.Entities[i], EntityPlace.Transform3D(chunk, i, origin), Material: rows[i].Material.Value, Ground: data));
            }
        }

        if (!_hasTerrain && found.Count > 0)
        {
            found.Sort(static (a, b) => a.CompareTo(b));
            AddTerrain(found[0].Ground!, found[0].Place.Origin, found[0].Material);
        }

        found.Clear();
        foreach (var chunk in Meshes<MeshInstance>(world))
        {
            var rows = chunk.ReadColumn<MeshInstance>();
            for (var i = 0; i < rows.Length; i++)
            {
                if (rows[i] is { Visible: true, GIMode: GIMode.Static, Mesh.Value: { } mesh })
                    Take(new EntityInput(chunk.Entities[i], EntityPlace.Transform3D(chunk, i, origin), mesh, rows[i].Material.Value));
            }
        }

        foreach (var chunk in Meshes<MultiMeshInstance>(world))
        {
            var rows = chunk.ReadColumn<MultiMeshInstance>();
            for (var i = 0; i < rows.Length; i++)
            {
                if (rows[i] is { Visible: true, GIMode: GIMode.Static, Instances.Value: { Mesh: { } mesh } copies })
                    Take(new EntityInput(chunk.Entities[i], EntityPlace.Transform3D(chunk, i, origin), mesh, rows[i].Material.Value, Copies: copies));
            }
        }

        foreach (var chunk in world.Query<TreeInstance, LocalTransform>())
        {
            var rows = chunk.ReadColumn<TreeInstance>();
            for (var i = 0; i < rows.Length; i++)
            {
                if (rows[i] is { Visible: true, Species.Value: { } species } && species.GetVariant(TreeInstances.VariantOf(rows[i], species), _generator) is { } tree)
                    Take(new EntityInput(chunk.Entities[i], EntityPlace.Transform3D(chunk, i, origin), Material: species.ResolveBarkMaterial(tree), Leaves: species.ResolveLeafMaterial(tree), Tree: tree));
            }
        }

        foreach (var chunk in world.Query<Forest, LocalTransform>())
        {
            var rows = chunk.ReadColumn<Forest>();
            for (var i = 0; i < rows.Length; i++)
            {
                if (rows[i] is { Visible: true, Trees.Value: { } trees })
                    Take(new EntityInput(chunk.Entities[i], EntityPlace.Transform3D(chunk, i, origin), Trees: trees));
            }
        }

        found.Sort(static (a, b) => a.CompareTo(b));
        foreach (var input in found)
            Add(input);

        void Take(in EntityInput input)
        {
            if (_cache is null)
                found.Add(input);
            else
                Add(input); // not hashed
        }
    }

    // Without what the engine made to show terrains, water and trees, and without what is bent by a skeleton.
    private static Query Meshes<T>(World world)
        where T : unmanaged => world.QueryBuilder().With<T>().With<LocalTransform>().Without<Ecs.Generated>().Without<Skinned>().Build();

    private void Add(in EntityInput input)
    {
        if (input.Mesh is { } mesh)
            AddMeshes(input.Entity, mesh, input.Material, input.Place, input.Copies);
        else if (input.Tree is { } tree)
            AddTree(input.Entity, tree, input.Material, input.Leaves, input.Place);
        else if (input.Trees is { } trees)
            AddTrees(input.Entity, trees.Species, trees.Data, input.Place);
    }

    // The sun of the day and night cycle, else the first light that is on.
    private void FindSun(World world, WorldCell origin)
    {
        if (_sunFound)
            return;
        foreach (var chunk in world.Query<DayCycle>())
        {
            var sun = chunk.ReadColumn<DayCycle>()[0].Sun;
            if (world.TryGet<DirectionalLightSource>(sun, out var light) && EntityPlace.TryModel(world, sun, origin, out var model))
                TakeSun(light, model);
        }

        foreach (var chunk in world.Query<DirectionalLightSource, LocalTransform>())
        {
            var lights = chunk.ReadColumn<DirectionalLightSource>();
            for (var i = 0; i < lights.Length; i++)
                TakeSun(lights[i], EntityPlace.Model(chunk, i, origin));
        }
    }

    private void TakeSun(in DirectionalLightSource light, in Matrix4x4 model)
    {
        var back = new Vector3(model.M31, model.M32, model.M33);
        if (_sunFound || !(light.Energy > 0f) || !(back.LengthSquared() > 1e-12f))
            return;
        _sunFound = true;
        SunDirection = Vector3.Normalize(back);
        SunRadiance = ColorSpace.SrgbToLinear(light.Color) * light.Energy;
    }

    private readonly record struct EntityInput(Entity Entity, Transform3D Place, Mesh? Mesh = null, Material? Material = null, Material? Leaves = null,
        MultiMesh? Copies = null, TreeMesh? Tree = null, TreePlacements? Trees = null, TerrainData? Ground = null)
    {
        private int Kind => Mesh is null ? Tree is null ? 3 : 2 : Copies is null ? 0 : 1;

        public int CompareTo(in EntityInput other)
        {
            var order = Kind.CompareTo(other.Kind);
            if (order == 0)
                order = Place.Origin.X.CompareTo(other.Place.Origin.X);
            if (order == 0)
                order = Place.Origin.Z.CompareTo(other.Place.Origin.Z);
            if (order == 0)
                order = Place.Origin.Y.CompareTo(other.Place.Origin.Y);
            return order != 0 ? order : Entity.Index.CompareTo(other.Entity.Index); // as they were spawned
        }
    }
}

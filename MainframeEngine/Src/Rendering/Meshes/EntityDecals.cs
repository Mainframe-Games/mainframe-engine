using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Ecs
{
    /// <summary>
    /// Projects a decal along the local <c>-Y</c> axis of an entity, with the textures and fades in a
    /// <see cref="DecalSettings"/> that many entities share (docs/rendering/lights-of-entities.md#decals). With a
    /// <see cref="LocalTransform"/> it is drawn in the world of the tree's root.
    /// </summary>
    /// <param name="settings">The settings, from <see cref="ResourceHandle.Of{T}"/>.</param>
    [Component]
    public struct DecalProjector(ResourceHandle<DecalSettings> settings)
    {
        /// <summary>The textures and fades.</summary>
        public ResourceHandle<DecalSettings> Settings = settings;

        /// <summary>The projection box in local units: X and Z span the texture, Y is the projection depth (Godot's <c>size</c>).</summary>
        public Vector3 Size = new(2f);

        /// <summary>Tints the albedo and emission and scales the coverage (alpha); sRGB.</summary>
        public Color Modulate = new(1f, 1f, 1f);

        /// <summary>No settings yet.</summary>
        public DecalProjector()
            : this(default(ResourceHandle<DecalSettings>))
        {
        }
    }
}

namespace MainframeEngine
{
    /// <summary>A decal of an entity in one frame.</summary>
    internal struct EntityDecal
    {
        public DecalSettings Settings;
        public Matrix4x4 Box;
        public Aabb Bounds;
        public Vector4 Modulate;
    }

    /// <summary>The decals of a tree's entities (#371), collected once a frame for the views to pick from.</summary>
    internal sealed class EntityDecals(World world)
    {
        private readonly Query _query = world.Query<DecalProjector, LocalTransform>();
        private World3D? _world3D;

        public List<EntityDecal> Rows { get; } = [];

        /// <summary>The settings among <see cref="Rows"/>, each once.</summary>
        public List<DecalSettings> Settings { get; } = [];

        public void Gather(World3D world3D)
        {
            Rows.Clear();
            Settings.Clear();
            if (!ReferenceEquals(_world3D, world3D))
            {
                Clear();
                _world3D = world3D;
                world3D.EntityDecals = this;
            }

            DecalSettings? last = null;
            foreach (var chunk in _query)
            {
                var projectors = chunk.ReadColumn<DecalProjector>();
                for (var i = 0; i < projectors.Length; i++)
                {
                    ref readonly var projector = ref projectors[i];
                    if (projector.Settings.Value is not { } settings || projector.Modulate.A <= 0f)
                        continue;
                    if (!ReferenceEquals(settings, last) && !Settings.Contains(settings))
                        Settings.Add(settings);
                    last = settings;
                    var box = DecalSelection.BoxOf(projector.Size, EntityPlace.Model(chunk, i, world3D.OriginCell));
                    Rows.Add(new EntityDecal
                    {
                        Settings = settings,
                        Box = box,
                        Bounds = DecalSelection.BoundsOf(box),
                        Modulate = new Vector4(projector.Modulate.R, projector.Modulate.G, projector.Modulate.B, projector.Modulate.A),
                    });
                }
            }
        }

        public void Clear()
        {
            Rows.Clear();
            Settings.Clear();
            if (_world3D is not null)
                _world3D.EntityDecals = null;
            _world3D = null;
        }
    }
}

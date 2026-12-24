using System.Numerics;
using MainframeEngine.Localization;

namespace MainframeEngine.Ecs
{
    /// <summary>
    /// A nameplate, a health bar, a prompt or a waypoint on the screen where an entity with a <see cref="LocalTransform"/> is
    /// (docs/ui/ui-of-entities.md#markers). The page with a <see cref="MarkerBoard"/> shows it.
    /// </summary>
    /// <param name="text">The main text.</param>
    /// <param name="style">The style, from <see cref="ResourceHandle.Of{T}"/>; <c>default</c> is a new <see cref="MarkerStyle"/>'s.</param>
    [Component]
    public struct UiMarker(StringName text, ResourceHandle<MarkerStyle> style = default)
    {
        /// <summary>The main text (a name, what a prompt does, where a waypoint leads), shown translated. <see cref="LabelTexts"/> has texts that a game makes up as it runs.</summary>
        [Export(Translatable = true)]
        public StringName Text = text;

        /// <summary>The second text (a title, the key of a prompt), shown translated.</summary>
        [Export(Translatable = true)]
        public StringName Subtext;

        /// <summary>From 0 to 1, for bars.</summary>
        public float Value = 1f;

        /// <summary>The file of an image that the document can show.</summary>
        public StringName Icon;

        /// <summary>From the entity to the point that is marked, in metres and along the axes of the world; above a head by default.</summary>
        public Vector3 Offset = new(0, 2, 0);

        /// <summary>Which kind it is, and when it is seen.</summary>
        public ResourceHandle<MarkerStyle> Style = style;

        /// <summary>Whether it is shown.</summary>
        public bool Visible = true;

        [NoStateHash]
        internal int Slot; // in EntityMarkers, from 1

        /// <summary>Without text.</summary>
        public UiMarker()
            : this(default)
        {
        }
    }

    /// <summary>
    /// On an entity with a <see cref="UiPage"/>: its document shows the <see cref="UiMarker"/>s of the world, as the rows of a data model called <c>markers</c>.
    /// <see cref="DefaultSource"/> is a document for it; a game copies it, or has its own with that model. A world has one.
    /// </summary>
    [Component]
    public struct MarkerBoard()
    {
        /// <summary>The engine's marker document: nameplates, health bars, prompts and waypoints.</summary>
        public const string DefaultSource = "Assets/UI/markers/markers.rml";

        /// <summary>Nearer markers draw on top of farther ones.</summary>
        public bool SortByDistance = true;

        /// <summary>At most this many occlusion rays per frame, shared round robin by the markers with <see cref="MarkerOcclusion.Physics"/>.</summary>
        public int OcclusionRaysPerFrame = 16;

        /// <summary>Seconds an occluded marker takes to fade out (and back in), so a ray flickering through foliage does not blink it.</summary>
        public float OcclusionFadeSeconds = 0.15f;

        /// <summary>
        /// How often the rows are rebuilt and re-sorted although no content changed, so distances shown in text and the
        /// draw order follow a moving camera (0 = every frame).
        /// </summary>
        public float ContentRefreshSeconds = 0.1f;
    }

    /// <summary>The markers of a world, gathered for the page that shows them.</summary>
    internal sealed class EntityMarkers(World world)
    {
        private static readonly MarkerStyle s_plain = new();
        private readonly Query _query = world.Query<UiMarker, LocalTransform>();
        private readonly EntitySlots<EntityMarker> _markers = new();

        public void Gather(List<Marker> into, WorldCell origin)
        {
            into.Clear();
            _markers.Begin();
            foreach (var chunk in _query)
            {
                var markers = chunk.ReadColumn<UiMarker>();
                for (var i = 0; i < markers.Length; i++)
                {
                    ref readonly var marker = ref markers[i];
                    if (!marker.Visible)
                        continue;
                    var entity = chunk.Entities[i];
                    var slot = marker.Slot;
                    if (!_markers.Meet(slot, entity))
                    {
                        chunk.Column<UiMarker>()[i].Slot = slot = _markers.Give(entity, static () => new EntityMarker());
                        _markers[slot].Start(world, entity);
                    }

                    var row = _markers[slot];
                    row.Read(marker, marker.Style.Value ?? s_plain, EntityPlace.In3D(chunk, i, origin));
                    into.Add(row);
                }
            }

            _markers.TakeBack();
        }
    }
}

namespace MainframeEngine
{
    /// <summary>
    /// What the <see cref="Ecs.UiMarker"/>s of a kind share: how the document shows them, and when they are seen.
    /// </summary>
    [EditorIcon("map-pin", Family = EditorIconFamily.Ui)]
    public sealed class MarkerStyle : Resource
    {
        /// <summary>The row template (<c>data-if="m.kind == 'nameplate'"</c>): the default document has <c>nameplate</c>, <c>health</c>, <c>prompt</c> and <c>waypoint</c>.</summary>
        [Export] public string Kind { get; set; } = "nameplate";

        /// <summary>A screen offset in dp (+Y down).</summary>
        [Export] public Vector2 ScreenOffset { get; set; }

        /// <summary>Hidden beyond this distance from the camera (0 = never).</summary>
        [ExportGroup("Distance")]
        [Export] public float MaxDistance { get; set; } = 50f;

        /// <summary>Fades out over this many metres before <see cref="MaxDistance"/>.</summary>
        [Export] public float FadeDistance { get; set; } = 5f;

        /// <summary>Shrinks with distance: full size at <see cref="ReferenceDistance"/> and nearer, never below <see cref="MinScale"/>.</summary>
        [Export] public bool ScaleWithDistance { get; set; }

        /// <summary>The distance up to which it has its full size, with <see cref="ScaleWithDistance"/>.</summary>
        [Export] public float ReferenceDistance { get; set; } = 10f;

        /// <summary>The smallest it gets, with <see cref="ScaleWithDistance"/>.</summary>
        [Export(Range = "0.05,1,0.01")] public float MinScale { get; set; } = 0.5f;

        /// <summary>What it does when its point is off the screen or behind the camera.</summary>
        [ExportGroup("Out of sight")]
        [Export] public MarkerOffscreen Offscreen { get; set; }

        /// <summary>The margin in dp that <see cref="MarkerOffscreen.ClampToEdge"/> keeps from the layer's edges.</summary>
        [Export] public float EdgeMargin { get; set; } = 32f;

        /// <summary>How the world hides it.</summary>
        [Export] public MarkerOcclusion Occlusion { get; set; }

        /// <summary>The layers occlusion rays hit.</summary>
        [Export(Flags = true)] public uint OcclusionMask { get; set; } = CollisionLayers.All;
    }

    /// <summary>A name in a component as the player reads it, looked up again only when the name or the locale is another.</summary>
    internal struct TranslatedName()
    {
        private Ecs.StringName _name;
        private TranslationSet? _locale;
        private string _shown = "";

        public string Of(Ecs.StringName name)
        {
            if (_name != name || !ReferenceEquals(_locale, Tr.CurrentSet))
                (_name, _locale, _shown) = (name, Tr.CurrentSet, name.IsEmpty ? "" : Tr._(name.Value));
            return _shown;
        }
    }

    /// <summary>The marker of an entity.</summary>
    internal sealed class EntityMarker : Marker
    {
        private Ecs.World _world = null!;
        private Ecs.Entity _entity;
        private TranslatedName _text = new();
        private TranslatedName _subtext = new();

        /// <summary>It is another entity's from now on.</summary>
        public void Start(Ecs.World world, Ecs.Entity entity)
        {
            (_world, _entity) = (world, entity);
            (IsOccluded, OcclusionAlpha) = (false, 1f);
        }

        public void Read(in Ecs.UiMarker marker, MarkerStyle style, Vector3 place) => Look = new MarkerLook
        {
            Kind = style.Kind,
            Text = _world.LabelTexts[_entity] ?? _text.Of(marker.Text),
            Subtext = _subtext.Of(marker.Subtext),
            Icon = marker.Icon.Value,
            Value = marker.Value,
            Point = place + marker.Offset,
            ScreenOffset = style.ScreenOffset,
            MaxDistance = style.MaxDistance,
            FadeDistance = style.FadeDistance,
            ScaleWithDistance = style.ScaleWithDistance,
            ReferenceDistance = style.ReferenceDistance,
            MinScale = style.MinScale,
            Offscreen = style.Offscreen,
            EdgeMargin = style.EdgeMargin,
            Occlusion = style.Occlusion,
            OcclusionMask = style.OcclusionMask,
        };

        public override bool IsHidden(PhysicsDirectSpaceState3D space, Vector3 eye) => Ecs.EntityPlace.IsBlocked(_world, _entity, space, eye, Look.Point, Look.OcclusionMask);
    }
}

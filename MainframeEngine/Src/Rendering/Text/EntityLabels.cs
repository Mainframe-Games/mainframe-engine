using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.Ecs
{
    /// <summary>
    /// Text in the 3D world at an entity with a <see cref="LocalTransform"/>, or on the 2D canvas at one with a <see cref="LocalTransform2D"/>: what <see cref="Ecs.TextLabel"/> and
    /// <see cref="Label2D"/> are for nodes, with the font and the outline in a <see cref="LabelStyle"/> that many entities share (docs/ui/labels-of-entities.md).
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="style">The style, from <see cref="ResourceHandle.Of{T}"/>; <c>default</c> is a new <see cref="LabelStyle"/>'s.</param>
    [Component]
    public struct TextLabel(StringName text, ResourceHandle<LabelStyle> style = default)
    {
        /// <summary>What it says, shown translated. Text that a game makes up as it runs goes to <see cref="LabelTexts"/> instead.</summary>
        [Export(Translatable = true)]
        public StringName Text = text;

        /// <summary>The font, the outline and how the label stands.</summary>
        public ResourceHandle<LabelStyle> Style = style;

        /// <summary>The colour (sRGB). Its alpha fades the outline too; at 0 nothing is drawn.</summary>
        public Color Color = new(1f, 1f, 1f);

        /// <summary>False hides it.</summary>
        public bool Visible = true;

        internal int Slot; // in EntityLabels or EntityCanvas, from 1

        /// <summary>Without text, for <see cref="LabelTexts"/> to have it.</summary>
        public TextLabel()
            : this(default)
        {
        }
    }

    /// <summary>
    /// What the <see cref="TextLabel"/>s and <see cref="UiMarker"/>s of a world say instead of the text in the component: names, numbers, all that is not known beforehand. A system
    /// takes it as <c>ResMut&lt;LabelTexts&gt;</c>; it is in every world of a scene tree.
    /// </summary>
    public sealed class LabelTexts
    {
        private readonly Dictionary<Entity, string> _texts = [];

        internal LabelTexts()
        {
        }

        /// <summary>How many entities have a text here.</summary>
        internal int Count => _texts.Count;

        /// <summary>
        /// The text of a label, shown as it is; null for the component's own. Also for an entity that <see cref="Commands"/> are about to spawn. It goes with the entity.
        /// </summary>
        /// <param name="label">The entity with the <see cref="TextLabel"/>.</param>
        public string? this[Entity label]
        {
            get => _texts.GetValueOrDefault(label);
            set
            {
                if (value is null)
                    _texts.Remove(label);
                else if (label.IsNull)
                    throw new ArgumentException("No entity.", nameof(label));
                else
                    _texts[label] = value;
            }
        }

        internal void ForgetTheDead(World world)
        {
            foreach (var entity in _texts.Keys)
            {
                if (!world.IsAlive(entity))
                    _texts.Remove(entity);
            }
        }
    }
}

namespace MainframeEngine
{
    /// <summary>The glyphs and colours of the label of one entity.</summary>
    internal sealed class EntityLabel
    {
        private string _text = "";
        private LabelLayout _layout;
        private TranslatedName _translated = new();
        private Color _color;
        private Color _outline;
        private (Vector4 Text, Vector4 Outline) _linear;

        public LabelRun Run { get; } = new();

        public void Set(StringName text, string? instead, in LabelLayout layout)
        {
            _layout = layout;
            _text = instead ?? _translated.Of(text);
        }

        /// <summary>The linear colours of a label.</summary>
        public (Vector4 Text, Vector4 Outline) Colors(in Color color, in Color outline)
        {
            if (color == _color && outline == _outline)
                return _linear;
            (_color, _outline) = (color, outline);
            return _linear = (Linear(color, 1f), Linear(outline, color.A));
        }

        /// <summary>Lays the text out if it is another one, once it is certain that something draws it.</summary>
        public void Sync() => Run.Update(_text, _layout);

        private static Vector4 Linear(in Color color, float alpha) =>
            new(ColorSpace.SrgbToLinear(color.R), ColorSpace.SrgbToLinear(color.G), ColorSpace.SrgbToLinear(color.B), color.A * alpha);
    }

    /// <summary>The labels of a tree's entities, collected once a frame for <see cref="Text3DRenderer"/>.</summary>
    internal sealed class EntityLabels
    {
        private static readonly LabelStyle s_plain = new();
        private readonly World _world;
        private readonly Query _query;
        private readonly EntitySlots<EntityLabel> _labels = new();
        private readonly List<Row> _rows = [];
        private readonly Action<EntityLabel> _release;
        private Text3DRenderer? _renderer;
        private World3D? _world3D;

        public EntityLabels(World world)
        {
            _world = world;
            _query = world.Query<TextLabel, LocalTransform>();
            _release = label => _renderer?.Release(label.Run);
        }

        /// <summary>A label in one frame.</summary>
        public struct Row
        {
            public EntityLabel Label;
            public LabelLook Look;
            public Matrix4x4 Model;

            /// <summary>The distances it is seen between; 0 is no bound.</summary>
            public float Begin;

            public float End;
        }

        public ReadOnlySpan<Row> Rows => CollectionsMarshal.AsSpan(_rows);

        /// <summary>The renderer that holds the atlas pages of the labels from now on.</summary>
        public void TakeOver(Text3DRenderer renderer) => _renderer = renderer;

        public void Gather(World3D world3D)
        {
            if (!ReferenceEquals(_world3D, world3D))
            {
                Clear();
                _world3D = world3D;
                world3D.EntityLabels = this;
            }

            _rows.Clear();
            _labels.Begin();
            var texts = _world.LabelTexts;
            var used = 0;
            foreach (var chunk in _query)
            {
                var labels = chunk.ReadColumn<TextLabel>();
                var ranges = chunk.Has<VisibilityRange>() ? chunk.ReadColumn<VisibilityRange>() : default;
                for (var i = 0; i < labels.Length; i++)
                {
                    ref readonly var label = ref labels[i];
                    var entity = chunk.Entities[i];
                    var text = texts.Count > 0 ? texts[entity] : null;
                    if (text is not null)
                        used++;
                    if (!label.Visible || label.Color.A <= 0f || (text is null ? label.Text.IsEmpty : text.Length == 0))
                        continue;
                    var slot = label.Slot;
                    if (!_labels.Meet(slot, entity))
                        chunk.Column<TextLabel>()[i].Slot = slot = _labels.Give(entity, static () => new EntityLabel());
                    var style = label.Style.Value ?? s_plain;
                    var run = _labels[slot];
                    run.Set(label.Text, text, style.Layout);
                    var (color, outline) = run.Colors(label.Color, style.OutlineColor);
                    var row = new Row
                    {
                        Label = run,
                        Model = EntityPlace.Model(chunk, i, world3D.OriginCell),
                        Look = new LabelLook
                        {
                            Color = color,
                            OutlineColor = outline,
                            Billboard = style.Billboard,
                            FixedPixelSize = style.FixedSize ? style.PixelSize : 0f,
                            Priority = style.TextRenderPriority,
                            OutlinePriority = style.OutlineRenderPriority,
                            ObjectId = EntityMeshes.ObjectIdBit | (uint)entity.Index,
                            NoDepthTest = style.NoDepthTest,
                            Cutout = style.AlphaCut == SpriteAlphaCut.Discard,
                            DoubleSided = style.DoubleSided,
                            IgnoreExposure = style.IgnoreExposure,
                        },
                    };
                    if (!ranges.IsEmpty)
                    {
                        var range = ranges[i].ToRenderRange();
                        (row.Begin, row.End) = (range.Begin, range.End);
                    }

                    _rows.Add(row);
                }
            }

            _labels.TakeBack(_release);
            if (texts.Count > used)
                texts.ForgetTheDead(_world);
        }

        public void Clear()
        {
            _rows.Clear();
            _labels.Clear(_release);
            if (_world3D is not null)
                _world3D.EntityLabels = null;
            _world3D = null;
        }
    }
}

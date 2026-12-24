namespace MainframeEngine.Ecs
{
    /// <summary>
    /// Makes an entity with a <see cref="LocalTransform2D"/> a bone that drawings bend with: what <see cref="Bone2D"/> is for a node (docs/2d/sprites-of-entities.md#bones).
    /// Any entity can be one: a limb below another, or a <see cref="Body2D"/> that the physics moves.
    /// </summary>
    /// <param name="skeleton">See <see cref="Skeleton"/>.</param>
    /// <param name="index">See <see cref="Index"/>.</param>
    /// <param name="rest">See <see cref="Rest"/>.</param>
    [Component]
    public struct CanvasBone(Entity skeleton, int index, Transform2D rest) : IEntityReferences
    {
        /// <summary>The entity whose bone it is, which every <see cref="CanvasSkin"/> on these bones names too. All it needs is a <see cref="LocalTransform2D"/>.</summary>
        public Entity Skeleton = skeleton;

        /// <summary>Which of its bones: the place in <see cref="PolygonDrawing.BoneWeights"/>.</summary>
        public int Index = index;

        /// <summary>Where the bone is, seen from the <see cref="Skeleton"/>, when nothing is bent.</summary>
        public Transform2D Rest = rest;

        /// <summary>A bone of nothing.</summary>
        public CanvasBone()
            : this(default, 0, Transform2D.Identity)
        {
        }

        /// <inheritdoc/>
        public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Skeleton);
    }

    /// <summary>
    /// Bends the <see cref="PolygonDrawing"/> of an entity's <see cref="Drawing"/> with bones. Entities with the same drawing can have skeletons of their own.
    /// </summary>
    /// <param name="skeleton">See <see cref="Skeleton"/>.</param>
    [Component]
    public struct CanvasSkin(Entity skeleton) : IEntityReferences
    {
        /// <summary>The entity that the <see cref="CanvasBone"/>s name.</summary>
        public Entity Skeleton = skeleton;

        internal int Slot; // its points in CanvasBones, from 1

        /// <inheritdoc/>
        public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Skeleton);
    }
}

namespace MainframeEngine
{
    using MainframeEngine.Ecs;

    /// <summary>Bends the drawings of the entities with a <see cref="CanvasSkin"/>, for <see cref="EntityCanvas"/>.</summary>
    internal sealed class CanvasBones(World world)
    {
        private readonly Query _bones = world.Query<CanvasBone, LocalTransform2D>();
        private readonly Query _skins = world.Query<CanvasSkin, Drawing, LocalTransform2D>();
        private readonly EntitySlots<Bent> _bent = new();
        private readonly Dictionary<Entity, int> _skeletons = [];
        private readonly List<Pose> _poses = []; // of the skeletons; those after the last stay for another frame

        private sealed class Pose
        {
            public Transform2D[] Moves = new Transform2D[8]; // from rest, seen from the skeleton
            public int Count;
            public Transform2D ToSkeleton; // from the canvas
        }

        private sealed class Bent
        {
            public readonly CanvasDrawList List = new();
            public Transform2D[] Moves = []; // seen from the drawing
        }

        /// <summary>Finds where the bones are. On the main thread, before <see cref="Bend"/>.</summary>
        public void Prepare()
        {
            if (_skins.IsEmpty && _bent.InUse == 0)
                return;
            _skeletons.Clear();
            foreach (var chunk in _bones)
            {
                var bones = chunk.ReadColumn<CanvasBone>();
                for (var i = 0; i < bones.Length; i++)
                {
                    ref readonly var bone = ref bones[i];
                    if (bone.Index < 0 || PoseOf(bone.Skeleton) is not { } pose)
                        continue;
                    if (bone.Index >= pose.Moves.Length)
                        Array.Resize(ref pose.Moves, Math.Max(bone.Index + 1, pose.Moves.Length * 2));
                    for (; pose.Count <= bone.Index; pose.Count++)
                        pose.Moves[pose.Count] = Transform2D.Identity;
                    pose.Moves[bone.Index] = pose.ToSkeleton * PlaceOf(chunk, i) * bone.Rest.AffineInverse();
                }
            }

            _bent.Begin();
            foreach (var chunk in _skins)
            {
                var skins = chunk.ReadColumn<CanvasSkin>();
                for (var i = 0; i < skins.Length; i++)
                {
                    if (!_bent.Meet(skins[i].Slot, chunk.Entities[i]))
                        chunk.Column<CanvasSkin>()[i].Slot = _bent.Give(chunk.Entities[i], static () => new Bent());
                }
            }

            _bent.TakeBack();
        }

        private Pose? PoseOf(Entity skeleton)
        {
            if (_skeletons.TryGetValue(skeleton, out var index))
                return _poses[index];
            if (!TryPlace(skeleton, out var place))
                return null;
            if (_skeletons.Count == _poses.Count)
                _poses.Add(new Pose());
            var pose = _poses[_skeletons.Count];
            _skeletons.Add(skeleton, _skeletons.Count);
            (pose.Count, pose.ToSkeleton) = (0, place.AffineInverse());
            return pose;
        }

        private bool TryPlace(Entity entity, out Transform2D place)
        {
            var has = world.TryGet<GlobalTransform2D>(entity, out var global);
            if (!has && world.TryGet<LocalTransform2D>(entity, out var local))
                (has, global) = (true, GlobalTransform2D.From(local));
            place = global.Value;
            return has;
        }

        private static Transform2D PlaceOf(in ChunkView chunk, int row) =>
            chunk.Has<GlobalTransform2D>() ? chunk.ReadColumn<GlobalTransform2D>()[row].Value : GlobalTransform2D.From(chunk.ReadColumn<LocalTransform2D>()[row]).Value;

        /// <summary>The drawing of an entity as its bones bend it; the drawing itself when there is nothing to bend. On any thread.</summary>
        /// <param name="skin">The entity's.</param>
        /// <param name="picture">What it shows.</param>
        /// <param name="place">Where it is on the canvas.</param>
        public CanvasDrawList Bend(in CanvasSkin skin, CanvasDrawing picture, in Transform2D place)
        {
            var rest = picture.List;
            if (picture is not PolygonDrawing { Skin: { } points } || points.Count != rest.VertexCount || !_skeletons.TryGetValue(skin.Skeleton, out var index))
                return rest;
            var bent = _bent[skin.Slot];
            var pose = _poses[index];
            if (bent.Moves.Length < pose.Count)
                bent.Moves = new Transform2D[pose.Moves.Length];
            var toSkeleton = pose.ToSkeleton * place;
            var fromSkeleton = toSkeleton.AffineInverse();
            for (var i = 0; i < pose.Count; i++)
                bent.Moves[i] = fromSkeleton * pose.Moves[i] * toSkeleton;
            bent.List.Bend(rest, points, bent.Moves.AsSpan(0, pose.Count));
            return bent.List;
        }
    }
}

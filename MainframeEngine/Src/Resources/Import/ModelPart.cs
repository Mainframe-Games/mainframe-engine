using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine;

/// <summary>What a <see cref="ModelPart"/> is.</summary>
internal enum ModelPartKind
{
    /// <summary>A place, for what is under it.</summary>
    Place,

    /// <summary>A mesh; with a <see cref="ModelPart.Skin"/> it bends with the skeleton it is under.</summary>
    Mesh,

    /// <summary>The bones of the model.</summary>
    Skeleton,

    /// <summary>What is under it goes with a bone.</summary>
    Attachment,

    /// <summary>The clips. It has no place.</summary>
    Clips,
}

/// <summary>
/// A part of a model as <see cref="ModelImporter"/> read it: what its entities (<see cref="ToEntities"/>) and its nodes (<see cref="ToNodes"/>) are made from (ADR 0402).
/// </summary>
internal sealed class ModelPart(ModelPartKind kind, string name)
{
    private readonly List<ModelPart> _children = [];

    public ModelPartKind Kind { get; } = kind;

    /// <summary>Its name: no two under the same part have the same, and none has a character that a <see cref="NodePath"/> does not allow.</summary>
    public string Name { get; private set; } = Sanitize(name);

    public ModelPart? Parent { get; private set; }

    public IReadOnlyList<ModelPart> Children => _children;

    public Vector3 Position { get; set; }

    public Quaternion Rotation { get; set; } = Quaternion.Identity;

    public Vector3 Scale { get; set; } = Vector3.One;

    public Transform3D Transform => Transform3D.FromTrs(Position, Rotation, Scale);

    /// <summary>What a <see cref="ModelPartKind.Mesh"/> shows.</summary>
    public Mesh? Mesh { get; set; }

    public Skin? Skin { get; set; }

    /// <summary>The bones of a <see cref="ModelPartKind.Skeleton"/>.</summary>
    public Rig? Rig { get; set; }

    /// <summary>The bone that a <see cref="ModelPartKind.Attachment"/> goes with.</summary>
    public string Bone { get; init; } = "";

    /// <summary>The clips of <see cref="ModelPartKind.Clips"/>; those of a library that comes first win.</summary>
    public List<AnimationLibrary> Libraries { get; init; } = [];

    public void Add(ModelPart child)
    {
        child.Name = Unique(child.Name, child);
        child.Parent = this;
        _children.Add(child);
    }

    public void Remove(ModelPart child)
    {
        _children.Remove(child);
        child.Parent = null;
    }

    public void Rename(string to)
    {
        to = Sanitize(to);
        Name = Parent?.Unique(to, this) ?? to;
    }

    /// <summary>The path of a part under this one, as the tracks of a clip have it; null for one that is not.</summary>
    public string? PathTo(ModelPart part)
    {
        if (part == this)
            return ".";
        var path = part.Name;
        for (var above = part.Parent; above is not null; above = above.Parent)
        {
            if (above == this)
                return path;
            path = $"{above.Name}/{path}";
        }

        return null;
    }

    /// <summary>The model as entities. Its clips are those of its first entity.</summary>
    /// <param name="numbers">The number of each part's entity in the prefab.</param>
    public EntityScene ToEntities(out Dictionary<ModelPart, int> numbers)
    {
        using var world = new World();
        var ids = new Dictionary<string, Entity>(StringComparer.Ordinal);
        var entities = new Dictionary<ModelPart, Entity>();
        Spawn(this, default, default);
        foreach (var clips in entities.Keys.Where(static part => part.Kind == ModelPartKind.Clips).ToArray())
            Animate(clips);
        var scene = EntityScene.FromWorld(world, ids, null, [], out var numbered);
        numbers = entities.ToDictionary(static pair => pair.Key, pair => numbered[pair.Value]);
        return scene;

        void Spawn(ModelPart part, Entity parent, Entity bones)
        {
            if (part.Kind == ModelPartKind.Clips)
            {
                entities[part] = parent;
                return;
            }

            var entity = world.Spawn(new LocalTransform(part.Position, part.Rotation, part.Scale));
            entities[part] = entity;
            if (!parent.IsNull)
            {
                world.Add(entity, new Parent(parent));
                EntitySceneReader.AddGlobalTransform(world, parent);
                EntitySceneReader.AddGlobalTransform(world, entity);
            }

            ids[part.Name.Length > 0 && !ids.ContainsKey(part.Name) ? part.Name : PathTo(part)!] = entity;
            switch (part)
            {
                case { Kind: ModelPartKind.Mesh, Mesh: { } mesh }:
                    world.Add(entity, new MeshInstance(ResourceHandle.Of(mesh)));
                    if (part.Skin is { } skin && !bones.IsNull)
                        world.Add(entity, new Skinned(bones, ResourceHandle.Of(skin)));
                    break;
                case { Kind: ModelPartKind.Skeleton, Rig: { } rig }:
                    world.Add(entity, new Skeleton(ResourceHandle.Of(rig)));
                    bones = entity;
                    break;
                case { Kind: ModelPartKind.Attachment }:
                    world.Add(entity, new BoneAttachment(part.Bone));
                    break;
            }

            foreach (var child in part._children)
                Spawn(child, entity, bones);
        }

        void Animate(ModelPart clips)
        {
            var animated = entities[clips];
            Entity bones = default;
            foreach (var track in clips.Libraries.SelectMany(static library => library.Animations).SelectMany(static clip => clip?.Tracks ?? []))
            {
                if (track is null or EventTrack || !track.Enabled || Find(track.Path.Path) is not { } moved || !entities.TryGetValue(moved, out var target))
                    continue;
                if (track is Position3DTrack { Bone.Length: > 0 } or Rotation3DTrack { Bone.Length: > 0 } or Scale3DTrack { Bone.Length: > 0 })
                {
                    if (moved.Kind == ModelPartKind.Skeleton)
                        bones = target;
                }
                else if (!world.Has<AnimationTarget>(target))
                {
                    world.Add(target, new AnimationTarget(animated, track.Path.Path));
                }
            }

            world.Add(animated, new Animator(ResourceHandle.Of(AnimationLibrary.Combine(clips.Libraries)), "") { Skeleton = bones == animated ? default : bones });
        }
    }

    /// <summary>The model as nodes, outside of the tree, all owned by the first.</summary>
    /// <param name="made">Gets the node of each part, if it is not null.</param>
    [SuppressMessage("Reliability", "CA2000", Justification = "The nodes belong to the root, which the caller has.")]
    public Node ToNodes(Dictionary<Node, ModelPart>? made = null)
    {
        return Make(this, null, null);

        Node Make(ModelPart part, Node? parent, Node? root)
        {
            Node node = part.Kind switch
            {
                ModelPartKind.Mesh => new MeshInstance3D { Mesh = part.Mesh, Skin = part.Skin },
                ModelPartKind.Skeleton => new Skeleton3D { BoneNames = part.Rig!.BoneNames, BoneParents = part.Rig.BoneParents, BoneRests = part.Rig.BoneRests },
                ModelPartKind.Attachment => new BoneAttachment3D { BoneName = part.Bone },
                ModelPartKind.Clips => new AnimationPlayer(),
                _ => new Node3D(),
            };
            node.Name = part.Name;
            if (node is Node3D placed)
                (placed.Position, placed.Rotation, placed.Scale) = (part.Position, part.Rotation, part.Scale);
            if (node is MeshInstance3D { Skin: not null } skinned)
                skinned.Skeleton = "..";
            if (node is AnimationPlayer player)
                player.Libraries.AddRange(part.Libraries);
            made?.Add(node, part);
            parent?.AddChild(node);
            node.Owner = root;
            foreach (var child in part._children)
                Make(child, node, root ?? node);

            return node;
        }
    }

    // What a clip's path leads to.
    private ModelPart? Find(string path)
    {
        var at = this;
        foreach (var name in path.Split('/'))
        {
            if (name is "." or "")
                continue;
            at = name == ".." ? at.Parent : at._children.Find(child => child.Name == name);
            if (at is null)
                return null;
        }

        return at;
    }

    private static string Sanitize(string name) => name is "." or ".."
        ? "_"
        : string.Create(name.Length, name, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = source[i] is '/' or ':' or '@' or '%' or '"' ? '_' : source[i];
        });

    // "Box" -> "Box2", "Box2" -> "Box3".
    private string Unique(string name, ModelPart part)
    {
        if (!Taken(name))
            return name;
        var stem = name.TrimEnd("0123456789".ToCharArray());
        var next = stem.Length < name.Length && int.TryParse(name.AsSpan(stem.Length), out var number) && number < int.MaxValue ? number + 1 : 2;
        while (Taken(stem + next.ToString(CultureInfo.InvariantCulture)))
            next++;
        return stem + next.ToString(CultureInfo.InvariantCulture);

        bool Taken(string candidate) => _children.Exists(other => other != part && other.Name == candidate);
    }
}

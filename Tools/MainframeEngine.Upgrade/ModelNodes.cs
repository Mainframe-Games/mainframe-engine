namespace MainframeEngine.Upgrade;

/// <summary>Models as the nodes that they had in 1.x, for the scenes that change them.</summary>
internal static class ModelNodes
{
    /// <summary>The nodes of a model file.</summary>
    /// <exception cref="InvalidDataException">It is not a model.</exception>
    public static Node Load(string path)
    {
        var root = Make(ResourceLoader.Load<PackedScene>(path).Model ?? throw new InvalidDataException($"'{path}' is not a model."), null);
        root.SceneFilePath = path;
        return root;
    }

    /// <summary>The nodes of a part and all that is under it.</summary>
    /// <param name="part">The part.</param>
    /// <param name="made">Gets the part of each node, if it is not null.</param>
    public static Node Make(ModelPart part, Dictionary<Node, ModelPart>? made)
    {
        Node node = part.Kind switch
        {
            ModelPartKind.Mesh => new MeshInstance3D { Mesh = part.Mesh, Skin = part.Skin, Skeleton = part.Skin is null ? "" : ".." },
            ModelPartKind.Skeleton => new Skeleton3D { BoneNames = part.Rig!.BoneNames, BoneParents = part.Rig.BoneParents, BoneRests = part.Rig.BoneRests },
            ModelPartKind.Attachment => new BoneAttachment3D { BoneName = part.Bone },
            ModelPartKind.Clips => new AnimationPlayer { Libraries = [.. part.Libraries] },
            _ => new Node3D(),
        };
        node.Name = part.Name;
        if (node is Node3D placed)
            (placed.Position, placed.Rotation, placed.Scale) = (part.Position, part.Rotation, part.Scale);
        made?.Add(node, part);
        foreach (var child in part.Children)
            node.AddChild(Make(child, made));
        return node;
    }
}

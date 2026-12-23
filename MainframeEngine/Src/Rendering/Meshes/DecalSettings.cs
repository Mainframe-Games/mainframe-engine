namespace MainframeEngine;

/// <summary>What the renderer reads of a decal besides its box and its colour: from a <see cref="Decal"/> or a <see cref="DecalSettings"/>.</summary>
internal interface IDecalSettings
{
    Texture2D? TextureAlbedo { get; }
    Texture2D? TextureNormal { get; }
    Texture2D? TextureOrm { get; }
    Texture2D? TextureEmission { get; }
    float EmissionEnergy { get; }
    float AlbedoMix { get; }
    float NormalFade { get; }
    float UpperFade { get; }
    float LowerFade { get; }
    bool DistanceFadeEnabled { get; }
    float DistanceFadeBegin { get; }
    float DistanceFadeLength { get; }
}

/// <summary>
/// The settings of a <see cref="Decal"/> as a resource, for the entities that share it through a <see cref="Ecs.DecalProjector"/>
/// (docs/rendering/lights-of-entities.md#decals).
/// </summary>
[EditorIcon("sticker")]
public sealed class DecalSettings : Resource, IDecalSettings
{
    /// <inheritdoc cref="Decal.TextureAlbedo"/>
    [ExportGroup("Textures")]
    [Export] public Texture2D? TextureAlbedo { get; set; }

    /// <inheritdoc cref="Decal.TextureNormal"/>
    [Export] public Texture2D? TextureNormal { get; set; }

    /// <inheritdoc cref="Decal.TextureOrm"/>
    [Export] public Texture2D? TextureOrm { get; set; }

    /// <inheritdoc cref="Decal.TextureEmission"/>
    [Export] public Texture2D? TextureEmission { get; set; }

    /// <inheritdoc cref="Decal.EmissionEnergy"/>
    [ExportGroup("Parameters")]
    [Export(Range = "0,16,0.01")] public float EmissionEnergy { get; set; } = 1f;

    /// <inheritdoc cref="Decal.AlbedoMix"/>
    [Export(Range = "0,1,0.01")] public float AlbedoMix { get; set; } = 1f;

    /// <inheritdoc cref="Decal.NormalFade"/>
    [Export(Range = "0,0.999,0.001")] public float NormalFade { get; set; }

    /// <inheritdoc cref="Decal.UpperFade"/>
    [Export(Range = "0,1,0.01")] public float UpperFade { get; set; } = 0.3f;

    /// <inheritdoc cref="Decal.LowerFade"/>
    [Export(Range = "0,1,0.01")] public float LowerFade { get; set; } = 0.3f;

    /// <inheritdoc cref="Decal.DistanceFadeEnabled"/>
    [ExportGroup("Distance fade")]
    [Export] public bool DistanceFadeEnabled { get; set; }

    /// <inheritdoc cref="Decal.DistanceFadeBegin"/>
    [Export(Range = "0,4096,0.01")] public float DistanceFadeBegin { get; set; } = 40f;

    /// <inheritdoc cref="Decal.DistanceFadeLength"/>
    [Export(Range = "0,4096,0.01")] public float DistanceFadeLength { get; set; } = 10f;

    /// <summary>The settings of <paramref name="node"/>, with the same textures. Its size and its colour belong to the entity.</summary>
    /// <param name="node">The node.</param>
    public static DecalSettings From(Decal node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new DecalSettings
        {
            TextureAlbedo = node.TextureAlbedo,
            TextureNormal = node.TextureNormal,
            TextureOrm = node.TextureOrm,
            TextureEmission = node.TextureEmission,
            EmissionEnergy = node.EmissionEnergy,
            AlbedoMix = node.AlbedoMix,
            NormalFade = node.NormalFade,
            UpperFade = node.UpperFade,
            LowerFade = node.LowerFade,
            DistanceFadeEnabled = node.DistanceFadeEnabled,
            DistanceFadeBegin = node.DistanceFadeBegin,
            DistanceFadeLength = node.DistanceFadeLength,
        };
    }
}

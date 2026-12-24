using Spine;

namespace MainframeEngine;

/// <summary>An animation pair's crossfade time (spine-godot's <c>SpineAnimationMix</c>).</summary>
[EditorIcon("arrows-right-left")]
public sealed class SpineAnimationMix : Resource
{
    [Export]
    public string From { get; set; } = "";

    [Export]
    public string To { get; set; } = "";

    /// <summary>Seconds.</summary>
    [Export]
    public float Mix { get; set; }
}

/// <summary>
/// A Spine skeleton and its atlas (spine-godot's <c>SpineSkeletonDataResource</c>): the <c>.atlas</c> (its pages load
/// through <see cref="ResourceLoader"/>, so their <c>.mfmeta</c> import settings apply), a binary <c>.skel</c> or a
/// <c>.json</c> export (Spine 4.3), the default crossfade and per-pair mixes. Loaded on first use and shared by every
/// <see cref="Ecs.SpineFigure"/> whose <see cref="SpineModel.Data"/> it is.
/// </summary>
[EditorIcon("bone")]
public sealed class SpineSkeletonDataResource : Resource
{
    private SkeletonData? _data;
    private AnimationStateData? _stateData;
    private Atlas? _atlas;

    /// <summary>The <c>.atlas</c> file (project path).</summary>
    [Export(File = "*.atlas")]
    public string AtlasRes { get; set; } = "";

    /// <summary>The skeleton export, <c>.skel</c> or <c>.json</c> (project path).</summary>
    [Export(File = "*.skel,*.json")]
    public string SkeletonFileRes { get; set; } = "";

    /// <summary>Crossfade between any two animations without their own mix, seconds.</summary>
    [Export]
    public float DefaultMix { get; set; }

    [Export]
    public List<SpineAnimationMix> AnimationMixes { get; set; } = [];

    /// <summary>The skeleton data (loads atlas and skeleton on first use; throws when they are missing or invalid).</summary>
    public SkeletonData SkeletonData
    {
        get
        {
            if (_data is not null)
                return _data;
            var assets = AssetDatabase.Current;
            _atlas = SpineContent.ReadAtlas(assets.ToAbsolutePath(AtlasRes), new CanvasTextureLoader());
            _data = SpineContent.ReadSkeletonData(assets.ToAbsolutePath(SkeletonFileRes), _atlas);
            return _data;
        }
    }

    /// <summary>The mixes for a new <see cref="AnimationState"/> (shared).</summary>
    public AnimationStateData AnimationStateData
    {
        get
        {
            if (_stateData is not null)
                return _stateData;
            return _stateData = MixesOf(SkeletonData);
        }
    }

    /// <summary>The mixes for skeleton data from these files.</summary>
    internal AnimationStateData MixesOf(SkeletonData data)
    {
        var state = new AnimationStateData(data) { DefaultMix = DefaultMix };
        foreach (var mix in AnimationMixes)
            if (data.FindAnimation(mix.From) is { } from && data.FindAnimation(mix.To) is { } to)
                state.SetMix(from, to, mix.Mix);
            else
                Log.Warning($"[Spine] '{ResourcePath ?? ResourceName}': mix {mix.From} → {mix.To} names an unknown animation.");
        return state;
    }

    // Atlas pages → engine textures, so the canvas samples them like the texture of any sprite (straight, as spine-godot draws
    // a 2D sprite: a premultiplied page is blended as it is).
    private sealed class CanvasTextureLoader : TextureLoader
    {
        public void Load(AtlasPage page, string path)
        {
            var texture = SpineCanvas.LoadPage(path);
            page.rendererObject = texture;
            page.width = texture.Width;
            page.height = texture.Height;
        }

        public void Unload(object texture)
        {
        }
    }
}

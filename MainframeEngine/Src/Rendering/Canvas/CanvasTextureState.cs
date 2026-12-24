namespace MainframeEngine;

/// <summary>Texture filtering of a canvas item (Godot's <c>CanvasItem.TextureFilterEnum</c>; mipmapped variants omitted).</summary>
public enum CanvasTextureFilter : byte
{
    /// <summary>None chosen: the canvas's own, linear.</summary>
    ParentNode,
    Nearest,
    Linear,
}

/// <summary>Texture repeat of a canvas item (Godot's <c>CanvasItem.TextureRepeatEnum</c>).</summary>
public enum CanvasTextureRepeat : byte
{
    /// <summary>None chosen: the canvas's own, disabled.</summary>
    ParentNode,
    Disabled,
    Enabled,
    Mirror,
}

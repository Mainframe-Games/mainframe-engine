namespace MainframeEngine.DevTools;

/// <summary>A rectangle of a tool's window, in dp.</summary>
internal readonly record struct ToolRect(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;

    public float Bottom => Y + Height;

    public bool IsEmpty => Width <= 0f || Height <= 0f;

    public bool Contains(float x, float y) => x >= X && x < Right && y >= Y && y < Bottom;
}

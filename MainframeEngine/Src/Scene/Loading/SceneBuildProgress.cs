namespace MainframeEngine;

/// <summary>
/// What code that builds a part of a scene on a worker (<see cref="SceneTree.AddToSceneAsync"/>) has of the load: it tells the loading screen how far it is, and learns that
/// nobody wants the result anymore.
/// </summary>
public sealed class SceneBuildProgress
{
    private volatile float _fraction;
    private volatile string _text = "Building the world";

    internal SceneBuildProgress(CancellationToken cancellation) => Cancellation = cancellation;

    /// <summary>Set when the load was cancelled, by another scene or the end of the game.</summary>
    public CancellationToken Cancellation { get; }

    /// <summary>How much is built, 0 to 1.</summary>
    public float Fraction => _fraction;

    /// <summary>What is being built.</summary>
    public string Text => _text;

    /// <summary>Tells how far the work is, and stops it when the load was cancelled.</summary>
    /// <param name="fraction">How much is built, 0 to 1.</param>
    /// <param name="text">What comes now, for the player; null for the same as before.</param>
    /// <exception cref="OperationCanceledException">The load was cancelled.</exception>
    public void Report(float fraction, string? text = null)
    {
        Cancellation.ThrowIfCancellationRequested();
        _fraction = Math.Clamp(fraction, 0f, 1f);
        if (text is not null)
            _text = text;
    }
}

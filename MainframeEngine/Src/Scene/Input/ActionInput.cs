using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The player pressed or released an action of the <see cref="InputMap"/>, and neither a UI nor a node took the input for itself: an event for systems, what
/// <see cref="Node.OnUnhandledInput"/> is for a node (docs/engine/ecs.md#input). <see cref="InputState"/> tells what is held, whoever took it.
/// </summary>
/// <param name="Action">The name of the action.</param>
/// <param name="Pressed">It was pressed, not released. An action with several inputs is released with the last of them.</param>
/// <param name="Position">Where the mouse was, in the window: for <see cref="SceneView.RayThrough"/> and <see cref="CanvasView.ToCanvas"/>.</param>
public readonly record struct ActionInput(StringName Action, bool Pressed, Vector2 Position);

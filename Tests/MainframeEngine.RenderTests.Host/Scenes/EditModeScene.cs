using System.Numerics;
using MainframeEngine.DevTools;
using MainframeEngine.Ecs;
using MainframeEngine.Upgrade;
using Silk.NET.Input;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>
/// Edit mode over a scene of three boxes (issue #411): it is opened, the box on the right is clicked, and it is closed again. Self-check: the entity under the
/// mouse is selected, and the game has its camera back.
/// </summary>
public sealed class EditModeScene(HostOptions host) : RenderTestGame(host)
{
    public const uint OpenFrame = 5, ClickFrame = 12, SelectedFrame = 24, CloseFrame = 26, CheckFrame = 30;

    private readonly MeshInstance3D[] _boxes = new MeshInstance3D[3];

    protected override void LoadScene()
    {
        var root = new Node3D { Name = "Root" };
        root.AddChild(new Camera3D { Position = new Vector3(0, 0, 8), Fov = 45f });
        for (var i = 0; i < _boxes.Length; i++)
        {
            _boxes[i] = new MeshInstance3D { Name = $"Box{i}", Position = new Vector3((i - 1) * 2, 0, 0), Mesh = new BoxMesh() };
            root.AddChild(_boxes[i]);
        }

        Show(root);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var mode = Tree.Tool as EditMode;
        switch (gameTime.FrameCount)
        {
            case OpenFrame or CloseFrame:
                ToggleEditMode();
                break;
            case ClickFrame when mode is not { IsOpen: true }:
                Fail("Edit mode did not open.");
                break;
            case ClickFrame:
                // The camera of edit mode starts where the game's is: 45 degrees high, 8 m away.
                var size = Tree.Root.Size;
                var perMetre = size.Y / 2f / (7.5f * MathF.Tan(float.DegreesToRadians(22.5f)));
                var at = ((size / 2f) + new Vector2(2f * perMetre, 0f)) / Tree.Root.PointScale;
                mode.HandleInput(new InputEventMouseMotion { Position = at });
                mode.HandleInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = true, Position = at });
                mode.HandleInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = false, Position = at });
                break;
            case SelectedFrame:
                if (mode is null || mode.Selected != Shown[_boxes[2]])
                    Fail($"Expected {Shown[_boxes[2]]} to be selected, got {mode?.Selected}.");
                break;
            case CheckFrame:
                if (mode is not { IsOpen: false } || Tree.Root.CameraOverride is not null || Tree.IsHeld)
                    Fail("Edit mode did not give the game back.");
                break;
        }
    }

    protected override void DisposeScene()
    {
    }
}

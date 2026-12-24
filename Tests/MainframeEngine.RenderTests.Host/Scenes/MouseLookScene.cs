using System.Numerics;
using Silk.NET.Input;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// The lit-shapes scene with a camera that mouse-looks while the right button is held (the free-fly camera's look
/// logic). With <c>--input &lt;frame&gt;</c> the host pushes a synthetic SDL right-drag, and the scene checks that the
/// camera turned and stopped looking when the button was released: SDL → Silk <c>IMouse</c> → <c>InputRouter</c> → <see cref="InputState"/>.
/// </summary>
public sealed class MouseLookScene(HostOptions host) : LitShapesScene(host)
{
    private const float LookSensitivity = 0.1f; // degrees per pixel

    private Camera3D _look = null!;
    private Vector2? _lastMouse;
    private float _yaw, _pitch;
    private bool _looking;
    private int _motions;
    private Vector3 _forwardBefore;
    private bool _checked;

    protected override void AddNodes(Node scene)
    {
        base.AddNodes(scene);
        _look = new Camera3D { Name = "LookCamera", Current = true, Position = Camera.Position };
        scene.AddChild(_look);
        _look.LookAt(new Vector3(0, 0.5f, 0));
        var forward = _look.GlobalForward;
        _pitch = float.RadiansToDegrees(MathF.Asin(Math.Clamp(forward.Y, -1f, 1f)));
        _yaw = float.RadiansToDegrees(MathF.Atan2(forward.Z, forward.X));
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        base.UpdateScene(gameTime);
        LookAround(World.Resource<InputState>());
        var start = Host.InputAtFrame;
        if (start == 0)
            return;
        if (gameTime.FrameCount == start)
            _forwardBefore = _look.GlobalForward;

        // The button-up is pushed on the drag's last frame and handled by the next event poll.
        if (!_checked && gameTime.FrameCount >= start + InputFrames + 2)
        {
            _checked = true;
            var turned = float.RadiansToDegrees(MathF.Acos(Math.Clamp(Vector3.Dot(_forwardBefore, _look.GlobalForward), -1f, 1f)));
            if (turned < 5f)
                Fail($"The camera turned {turned:F2} degrees after the synthetic right-drag; expected the drag to look around.");
            if (_looking)
                Fail("The camera still looks after the synthetic button release.");
            if (_motions < 10)
                Fail($"Only {_motions} mouse-motion events reached the camera.");
        }
    }

    // While the right mouse button is held, the mouse turns the camera.
    private void LookAround(InputState input)
    {
        _looking = input.IsMouseButtonPressed(MouseButton.Right);
        if (!_looking)
        {
            _lastMouse = null;
            return;
        }

        var mouse = input.MousePosition;
        if (_lastMouse is { } last && last != mouse)
        {
            _motions++;
            _yaw += (mouse.X - last.X) * LookSensitivity;
            _pitch = Math.Clamp(_pitch - (mouse.Y - last.Y) * LookSensitivity, -89f, 89f);
            var (sinYaw, cosYaw) = MathF.SinCos(float.DegreesToRadians(_yaw));
            var (sinPitch, cosPitch) = MathF.SinCos(float.DegreesToRadians(_pitch));
            _look.LookAt(_look.Position + new Vector3(cosYaw * cosPitch, sinPitch, sinYaw * cosPitch));
        }

        _lastMouse = mouse;
    }
}

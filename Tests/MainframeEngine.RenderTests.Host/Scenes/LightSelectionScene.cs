using System.Globalization;
using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// ADR 0217: 24 point lights, more than the lights UBO holds (16), in three groups of eight along a floor — red at
/// x = −24, green at 0, blue at +24, the first light of each casting shadows. The camera looks at the red group until
/// frame <see cref="TeleportFrame"/>, then at the blue one (added last: before nearest-light selection it never lit).
/// Since ADR 0306 the unshadowed lamps are clustered and the UBO holds only the three casters (well under 16): the
/// self-checks on the capture frames check that split, and that each caster has its cube. The nearest-first order past
/// the UBO limit is unit-tested (<c>LightSelectionTests</c>).
/// </summary>
public sealed class LightSelectionScene(HostOptions host) : ShadowSceneBase(host)
{
    public const uint RedFrame = 10;
    public const uint BlueFrame = 24;
    private const uint TeleportFrame = 14;

    private static readonly float[] GroupX = [-24f, 0f, 24f];
    private static readonly Vector3[] GroupColor = [new(1f, 0.35f, 0.25f), new(0.35f, 1f, 0.4f), new(0.3f, 0.5f, 1f)];

    private int _checks;

    protected override bool HasSky => false;

    protected override void Build(Node3D scene)
    {
        LookAtGroup(0);
        Environment.AmbientColor = new Vector3(0.06f, 0.06f, 0.07f);
        scene.AddChild(new MeshInstance3D { Name = "Floor", Mesh = new PlaneMesh { Size = new Vector2(80, 16) }, MaterialOverride = Plain(200, 200, 200) });

        var box = new BoxMesh();
        for (var g = 0; g < GroupX.Length; g++)
        {
            scene.AddChild(new MeshInstance3D { Name = $"Box{g}", Position = new Vector3(GroupX[g], 0.5f, 0), Mesh = box, MaterialOverride = Plain(220, 220, 220) });
            for (var n = 0; n < 8; n++)
            {
                var light = new OmniLight3D
                {
                    Name = string.Create(CultureInfo.InvariantCulture, $"Lamp{g}_{n}"),
                    Position = new Vector3(GroupX[g] - 4.5f + n % 4 * 3f, 0.8f, n < 4 ? -2f : 2f),
                    Color = GroupColor[g],
                    Energy = 2f,
                    Range = 3.5f,
                    CastsShadows = n == 0,
                };
                scene.AddChild(light);
            }
        }
    }

    private void LookAtGroup(int group)
    {
        Camera.Position = new Vector3(GroupX[group], 6f, 9f);
        Camera.LookAt(new Vector3(GroupX[group], 0f, 0f));
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (gameTime.FrameCount == TeleportFrame)
            LookAtGroup(2);
    }

    private protected override void OnHostMainPass(in GameTime gameTime)
    {
        base.OnHostMainPass(gameTime);
        if (gameTime.FrameCount == RedFrame || gameTime.FrameCount == BlueFrame)
            Check();
    }

    // The three casters are the lights in the UBO, each with its cube; the other 21 lamps are clustered (ADR 0306).
    private void Check()
    {
        _checks++;
        var environment = Root.World3D.Lights;
        var lights = environment.PointLights;
        if (environment.ShadedPointCount != 3)
            Fail(string.Create(CultureInfo.InvariantCulture, $"the lights UBO holds {environment.ShadedPointCount} point lights, expected the 3 casters"));
        for (var i = 0; i < Math.Min(3, lights.Count); i++)
            if (!lights[i].CastsShadows)
                Fail(string.Create(CultureInfo.InvariantCulture, $"UBO slot {i} holds an unshadowed light at {lights[i].Position}"));
        if (environment.ClusteredLightCount < 7)
            Fail(string.Create(CultureInfo.InvariantCulture, $"the clusters hold {environment.ClusteredLightCount} lights, expected at least the near group's 7 unshadowed lamps"));

        if (Shadows is not { } shadows)
        {
            Fail("no shadow system");
            return;
        }

        var faces = 0;
        foreach (var pass in shadows.Passes)
        {
            if (pass.Kind != ShadowPassKind.CubeFace)
                continue;
            faces++;
            if (pass.LightIndex >= 3 || !lights[pass.LightIndex].CastsShadows)
                Fail(string.Create(CultureInfo.InvariantCulture, $"cube face pass {pass.Index} shadows light {pass.LightIndex}, which is not a caster in the UBO"));
        }

        if (faces != 18)
            Fail(string.Create(CultureInfo.InvariantCulture, $"expected 18 cube faces (the three casters), got {faces}"));
    }

    protected override void DisposeScene()
    {
        if (_checks != 2)
            Fail($"the selection self-check ran {_checks} times, expected 2");
        base.DisposeScene();
    }
}

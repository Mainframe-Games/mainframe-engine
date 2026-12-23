using System.Numerics;

namespace MainframeEngine.Tests.Physics;

/// <summary>Raycasts, shape casts, overlaps, MoveAndSlide and interpolation in 3D.</summary>
public class Physics3DQueryTests : IDisposable
{
    private readonly PhysicsHarness3D _h;

    public Physics3DQueryTests()
        : this(jolt: false)
    {
    }

    protected Physics3DQueryTests(bool jolt) => _h = new PhysicsHarness3D(jolt: jolt);

    public void Dispose() => _h.Dispose();

    // ---- queries ------------------------------------------------------------------------------------------------

    [Fact]
    public void RayCastHitsTheClosestBodyWithPositionNormalAndShape()
    {
        var floor = _h.AddFloor();
        var box = _h.AddStaticBox(new Vector3(0, 2, 0), new Vector3(2, 2, 2), name: "Box");

        Assert.True(_h.Query.RayCast(new Vector3(0, 10, 0), new Vector3(0, -10, 0), out var hit));
        Assert.Same(box, hit.Collider);
        Assert.Same(box.GetChild(0), hit.Shape);
        Assert.Equal(3, hit.Position.Y, 3);
        Assert.Equal(Vector3.UnitY, hit.Normal);
        Assert.Equal(0.35f, hit.Fraction, 3);

        // Excluded box, or a mask without its layer: the floor is next.
        Assert.True(_h.Query.RayCast(new Vector3(0, 10, 0), new Vector3(0, -10, 0), out hit, exclude: box));
        Assert.Same(floor, hit.Collider);
        Assert.Equal(0, hit.Position.Y, 3);
        box.CollisionLayer = CollisionLayers.Layer(5);
        Assert.True(_h.Query.RayCast(new Vector3(0, 10, 0), new Vector3(0, -10, 0), out hit, CollisionLayers.Layer(1)));
        Assert.Same(floor, hit.Collider);

        // Misses: pointing away, too short, nothing in the mask.
        Assert.False(_h.Query.RayCast(new Vector3(0, 10, 0), new Vector3(0, 20, 0), out _));
        Assert.False(_h.Query.RayCast(new Vector3(0, 10, 0), new Vector3(0, 5, 0), out _));
        Assert.False(_h.Query.RayCast(new Vector3(0, 10, 0), new Vector3(0, -10, 0), out _, CollisionLayers.Layer(9)));
    }

    [Fact]
    public void RayCastSeesBodiesMovedByCodeBeforeTheNextStepButNeverAreas()
    {
        var box = _h.AddStaticBox(new Vector3(0, 0, 0), Vector3.One);
        _h.AddArea(new Vector3(20, 0, 0), new Vector3(4, 4, 4));
        _h.Run(1);
        box.Position = new Vector3(10, 0, 0);
        Assert.True(_h.Query.RayCast(new Vector3(10, 5, 0), new Vector3(10, -5, 0), out var hit));
        Assert.Same(box, hit.Collider);
        Assert.False(_h.Query.RayCast(new Vector3(20, 5, 0), new Vector3(20, -5, 0), out _));
    }

    [Fact]
    public void AKinematicMoveWaitsForTheStepWhateverIsAskedOrChangedBefore()
    {
        var bodies = new AnimatableBody3D[3];
        for (var i = 0; i < bodies.Length; i++)
        {
            bodies[i] = new AnimatableBody3D { Name = $"B{i}" };
            bodies[i].AddChild(new CollisionShape3D { Shape = new BoxShape3D() });
            bodies[i].Position = new Vector3(0, 0, i * 5);
            _h.Add(bodies[i]);
        }

        _h.Run(2);
        for (var round = 0; round < 3; round++)
        {
            foreach (var body in bodies)
            {
                body.Position = new Vector3(round * 4f + 2f, 0, body.Position.Z); // absolute: read outside the step it is the interpolated pose
                Assert.True(Hits(body, round * 4f)); // where it was at the last step, for the ones moved before too
            }

            ((CollisionShape3D)bodies[1].GetChild(0)).Shape = new BoxShape3D { Size = new Vector3(1.5f) }; // while its move waits
            foreach (var body in bodies)
            {
                Assert.True(Hits(body, round * 4f));
                body.Position = new Vector3(round * 4f + 4f, 0, body.Position.Z); // moved again
            }

            _h.Run(1);
            foreach (var body in bodies)
            {
                Assert.True(Hits(body, round * 4f + 4f));
                Assert.False(Hits(body, round * 4f));
            }
        }

        // Freed while its move waits.
        bodies[0].Position = new Vector3(13, 0, 0);
        Assert.True(Hits(bodies[0], 12f));
        bodies[0].Dispose();
        _h.Run(1);
        Assert.False(_h.Query.RayCast(new Vector3(12, 5, 0), new Vector3(12, -5, 0), out _));

        bool Hits(Node3D body, float x) =>
            _h.Query.RayCast(new Vector3(x, 5, body.Position.Z), new Vector3(x, -5, body.Position.Z), out var hit) && ReferenceEquals(hit.Collider, body);
    }

    [Fact]
    public void RayCastFromInsideAConvexShapeHitsItAtTheOriginOrSkipsItLikeGodot()
    {
        var floor = _h.AddFloor();
        var box = _h.AddStaticBox(new Vector3(0, 2, 0), new Vector3(2, 2, 2), name: "Box");

        Assert.True(_h.Query.RayCast(new Vector3(0, 2, 0), new Vector3(0, -10, 0), out var hit));
        Assert.Same(box, hit.Collider);
        Assert.Equal(0, hit.Fraction);
        Assert.Equal(Vector3.Zero, hit.Normal);

        // hitFromInside: false (Godot's default): the box is skipped, the floor behind it is hit.
        Assert.True(_h.Query.RayCast(new Vector3(0, 2, 0), new Vector3(0, -10, 0), out hit, hitFromInside: false));
        Assert.Same(floor, hit.Collider);
        Assert.Equal(0, hit.Position.Y, 3);
    }

    [Fact]
    public void RayCastNodeUpdatesEachPhysicsStepFromItsGlobalTransform()
    {
        var box = _h.AddStaticBox(new Vector3(0, 0, -5), Vector3.One, name: "Target");
        var holder = _h.Add(new StaticBody3D { Name = "Holder" });
        holder.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.5f } });
        var ray = new RayCast3D { TargetPosition = new Vector3(0, 0, -10) };
        holder.AddChild(ray);

        // Nothing before the first physics step: results come from the step.
        Assert.False(ray.IsColliding());
        _h.Run(1);
        Assert.True(ray.IsColliding());
        Assert.Same(box, ray.GetCollider());
        Assert.Equal(-4.5f, ray.GetCollisionPoint().Z, 3);
        Assert.Equal(Vector3.UnitZ, ray.GetCollisionNormal());

        // Turned away: still the old result until the next step, or now with ForceRaycastUpdate.
        holder.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        Assert.True(ray.IsColliding());
        ray.ForceRaycastUpdate();
        Assert.False(ray.IsColliding());
        Assert.Null(ray.GetCollider());

        // The parent (a body the ray starts inside) is excluded by default; with ExcludeParent off it is skipped
        // anyway because HitFromInside is off, and hit once that is on.
        holder.Rotation = Quaternion.Identity;
        ray.ExcludeParent = false;
        _h.Run(1);
        Assert.Same(box, ray.GetCollider());
        ray.HitFromInside = true;
        _h.Run(1);
        Assert.Same(holder, ray.GetCollider());

        // Disabled: nothing; mask without the target's layer: nothing.
        ray.HitFromInside = false;
        ray.Enabled = false;
        _h.Run(1);
        Assert.False(ray.IsColliding());
        ray.Enabled = true;
        ray.CollisionMask = CollisionLayers.Layer(7);
        _h.Run(1);
        Assert.False(ray.IsColliding());
    }

    [Fact]
    public void ShapeCastReportsTheSafeFractionAndSurfaceNormal()
    {
        var floor = _h.AddFloor();
        var sphere = new SphereShape3D { Radius = 0.5f };
        var from = Transform3D.FromTrs(new Vector3(0, 5, 0), Quaternion.Identity, Vector3.One);

        Assert.True(_h.Query.ShapeCast(sphere, from, new Vector3(0, -10, 0), out var hit));
        Assert.Same(floor, hit.Collider);
        Assert.Equal(0.45f, hit.Fraction, 2); // travels 4.5 of 10
        Assert.Equal(1, hit.Normal.Y, 3);
        Assert.Equal(0, hit.Position.Y, 2);

        Assert.False(_h.Query.ShapeCast(sphere, from, new Vector3(0, -3, 0), out _));
        Assert.False(_h.Query.ShapeCast(sphere, from, new Vector3(0, -10, 0), out _, exclude: floor));
        Assert.Throws<NotSupportedException>(() => _h.Query.ShapeCast(new ConcavePolygonShape3D(), from, Vector3.UnitY, out _));
    }

    [Fact]
    public void IntersectShapeAndPointFindOverlappingBodies()
    {
        var a = _h.AddStaticBox(new Vector3(0, 0, 0), Vector3.One, name: "A");
        var b = _h.AddStaticBox(new Vector3(1.5f, 0, 0), Vector3.One, name: "B");
        _h.AddStaticBox(new Vector3(10, 0, 0), Vector3.One, name: "Far");

        var results = new List<CollisionObject3D>();
        var probe = new BoxShape3D { Size = new Vector3(2, 1, 1) };
        Assert.Equal(2, _h.Query.IntersectShape(probe, Transform3D.FromTrs(new Vector3(0.75f, 0, 0), Quaternion.Identity, Vector3.One), results));
        Assert.Contains(a, results);
        Assert.Contains(b, results);

        results.Clear();
        Assert.Equal(1, _h.Query.IntersectPoint(new Vector3(1.6f, 0.2f, 0), results));
        Assert.Same(b, results[0]);
        results.Clear();
        Assert.Equal(0, _h.Query.IntersectPoint(new Vector3(0.75f, 0, 0), results)); // the gap between A and B
    }

    [Fact]
    public void ConcaveAndHeightMapShapesCollideOnStaticBodies()
    {
        var terrain = new StaticBody3D { Name = "Terrain" };
        terrain.AddChild(new CollisionShape3D
        {
            Shape = new HeightMapShape3D { MapWidth = 3, MapDepth = 3, MapData = [0, 0, 0, 0, 1, 0, 0, 0, 0] },
            Scale = new Vector3(4, 1, 4),
        });
        _h.Add(terrain);
        var ramp = new StaticBody3D { Name = "Ramp", Position = new Vector3(20, 0, 0) };
        ramp.AddChild(new CollisionShape3D
        {
            Shape = new ConcavePolygonShape3D { Faces = [new(-5, 0, -5), new(-5, 0, 5), new(5, 0, -5), new(5, 0, -5), new(-5, 0, 5), new(5, 0, 5)] },
        });
        _h.Add(ramp);

        Assert.True(_h.Query.RayCast(new Vector3(0.2f, 5, 0.2f), new Vector3(0.2f, -5, 0.2f), out var hit));
        Assert.Same(terrain, hit.Collider);
        Assert.InRange(hit.Position.Y, 0.85f, 0.97f); // next to the raised centre sample (1 at the centre, 0 at ±4)

        var ball = new RigidBody3D { Name = "Ball", Position = new Vector3(21, 3, 1) };
        ball.AddChild(new CollisionShape3D { Shape = new SphereShape3D() });
        _h.Add(ball);
        _h.RunSeconds(2f);
        Assert.InRange(ball.Position.Y, 0.45f, 0.56f);
    }

    /// <summary>A height map and its triangles as a mesh, side by side: rays from everywhere hit both alike.</summary>
    [Theory]
    [InlineData(17, 17, 1f, 1f, 1f, 0f)]
    [InlineData(12, 7, 1f, 1f, 1f, 0f)] // rays past the shorter side find nothing
    [InlineData(5, 18, 2f, 0.5f, 1.5f, 0.6f)]
    [InlineData(40, 4, 0.5f, 1f, 1f, 0f)] // too long for a square
    [InlineData(3, 9, 1f, 1f, 1f, 0f)]
    [InlineData(9, 9, 1f, 1f, -1f, 0.6f)] // mirrored
    [InlineData(9, 9, -1f, 1f, 1f, 0f)]
    public void HeightMapsAreTheirTriangles(int width, int depth, float x, float y, float z, float turn)
    {
        var rng = new Random(width * 100 + depth);
        var map = new HeightMapShape3D { MapWidth = width, MapDepth = depth, MapData = [.. Enumerable.Range(0, width * depth).Select(_ => rng.NextSingle() * 2f)] };
        var place = new Transform3D(Basis.FromQuaternion(Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn)) *
            new Basis(Vector3.UnitX * x, Vector3.UnitY * y, Vector3.UnitZ * z), new Vector3(3, 1, -2));
        var apart = new Vector3(0, 0, 200);
        Shape3D[] shapes = [map, new ConcavePolygonShape3D { Faces = map.GetFaces().ToArray() }];
        for (var i = 0; i < shapes.Length; i++)
        {
            var body = new StaticBody3D { Name = $"Ground{i}", Position = apart * i };
            body.AddChild(new CollisionShape3D { Shape = shapes[i], Transform = place });
            _h.Add(body);
        }

        var hits = 0;
        var reach = new Vector3(width, 0, depth) * 0.6f * MathF.Max(MathF.Abs(x), MathF.Abs(z));
        for (var i = 0; i < 1000; i++)
        {
            var from = place.Origin + new Vector3(rng.NextSingle() * 2 - 1, 0, rng.NextSingle() * 2 - 1) * reach + new Vector3(0, i % 4 == 0 ? -6 : 8, 0);
            var to = place.Origin + new Vector3(rng.NextSingle() * 2 - 1, 0, rng.NextSingle() * 2 - 1) * reach + new Vector3(0, i % 4 == 0 ? 8 : -6, 0);
            var found = _h.Query.RayCast(from, to, out var hit);
            var wanted = _h.Query.RayCast(from + apart, to + apart, out var expected);
            if (found != wanted) // only within a hair of an edge
            {
                Assert.True(_h.Query.RayCast(from, to + new Vector3(0.02f, 0, 0.02f), out _) != found || _h.Query.RayCast(from, to - new Vector3(0.02f, 0, 0.02f), out _) != found,
                    $"ray {i}: {found}, its triangles {wanted}");
                continue;
            }

            if (!found)
                continue;
            hits++;
            Assert.InRange(Vector3.Distance(hit.Position + apart, expected.Position), 0f, 0.03f);
        }

        Assert.InRange(hits, 200, 999);
    }

    [Fact]
    public void ALargeMeshOrMapIsReadyForTheFirstQueryAndFollowsChanges()
    {
        var map = new HeightMapShape3D { MapWidth = 65, MapDepth = 65, MapData = [.. Enumerable.Repeat(1f, 65 * 65)] };
        var mesh = new ConcavePolygonShape3D { Faces = map.GetFaces().ToArray() };
        var apart = new Vector3(100, 0, 0);
        foreach (var (shape, position) in new (Shape3D, Vector3)[] { (map, Vector3.Zero), (mesh, apart) })
        {
            var body = new StaticBody3D { Position = position };
            body.AddChild(new CollisionShape3D { Shape = shape });
            _h.Add(body);
        }

        Assert.Equal(1f, HeightUnder(Vector3.Zero), 3);
        Assert.Equal(1f, HeightUnder(apart), 3);

        // Twice: the second change comes while the first is being made.
        map.MapData = [.. Enumerable.Repeat(2f, 65 * 65)];
        map.MapData = [.. Enumerable.Repeat(3f, 65 * 65)];
        mesh.Faces = [.. mesh.Faces.Select(p => p + Vector3.UnitY)];
        mesh.Faces = [.. mesh.Faces.Select(p => p + Vector3.UnitY)];
        Assert.Equal(3f, HeightUnder(Vector3.Zero), 3);
        Assert.Equal(3f, HeightUnder(apart), 3);

        float HeightUnder(Vector3 at) =>
            _h.Query.RayCast(at + new Vector3(0.3f, 10, 0.4f), at + new Vector3(0.3f, -10, 0.4f), out var hit) ? hit.Position.Y : float.NaN;
    }

    [Fact]
    public void ConcaveShapesAreIgnoredOnDynamicBodies()
    {
        var body = new RigidBody3D { Name = "Bad" };
        body.AddChild(new CollisionShape3D { Shape = new ConcavePolygonShape3D { Faces = [Vector3.Zero, Vector3.UnitX, Vector3.UnitZ] } });
        _h.Add(body);
        _h.Run(2); // logs an error, does not throw
        Assert.False(_h.Query.RayCast(new Vector3(0.2f, 5, 0.2f), new Vector3(0.2f, -5, 0.2f), out _));
    }

    [Fact]
    public void AllShapeTypesProduceBodiesAndScaleIsApplied()
    {
        Shape3D[] shapes =
        [
            new BoxShape3D(), new SphereShape3D(), new CapsuleShape3D(), new CylinderShape3D(),
            new ConvexPolygonShape3D { Points = [new(-0.5f, -0.5f, -0.5f), new(0.5f, -0.5f, -0.5f), new(0, 0.5f, -0.5f), new(0, 0, 0.5f)] },
        ];
        float[] tops = [1f, 1f, 2f, 2f, 0.5f]; // at x = z = 0, scaled x2
        for (var i = 0; i < shapes.Length; i++)
        {
            var body = new StaticBody3D { Position = new Vector3(i * 5, 0, 0), Scale = new Vector3(2) };
            body.AddChild(new CollisionShape3D { Shape = shapes[i] });
            _h.Add(body);
            Assert.True(_h.Query.RayCast(new Vector3(i * 5, 10, 0), new Vector3(i * 5, -10, 0), out var hit), shapes[i].GetType().Name);
            Assert.Same(body, hit.Collider);
            Assert.True(MathF.Abs(hit.Position.Y - tops[i]) < 0.01f, $"{shapes[i].GetType().Name} top at {hit.Position.Y}, expected {tops[i]}");
        }
    }

    // ---- MoveAndSlide -------------------------------------------------------------------------------------------

    private WalkerCharacter3D AddCharacter(Vector3 position, float radius = 0.4f, float height = 1.8f)
    {
        // Uninterpolated, so tests read the physics pose right after a tick.
        var character = new WalkerCharacter3D { Name = "Character", Position = position, PhysicsInterpolation = false };
        character.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = radius, Height = height } });
        return _h.Add(character);
    }

    [Fact]
    public void CharacterStartingExactlyOnALargeFloorWalksAway()
    {
        // A capsule whose bottom starts exactly on a big box's top face (the Driving Range player on its CSG ground):
        // recovery must see the touch, or every cast starts overlapping and the body never moves.
        _h.AddStaticBox(new Vector3(45, -5, -5.5f), new Vector3(125, 10, 130), name: "Ground");
        var character = AddCharacter(new Vector3(0, 1, 0), radius: 0.5f, height: 2f);
        character.Walk = new Vector3(0, 0, -5);
        _h.RunSeconds(1f);

        Assert.True(character.IsOnFloor(), $"at {character.Position}, velocity {character.Velocity}");
        Assert.InRange(character.Position.Z, -5.2f, -4.8f);
        Assert.InRange(character.Position.Y, 1f, 1f + 2 * character.SafeMargin);
    }

    [Fact]
    public void CharacterRestingWithGodotsMarginHoldsItsHeight()
    {
        // Godot's default safe margin (1 mm): the body settles within the margin and stays there (no creep).
        _h.AddStaticBox(new Vector3(45, -5, -5.5f), new Vector3(125, 10, 130), name: "Ground");
        var character = AddCharacter(new Vector3(0, 1.05f, 0), radius: 0.5f, height: 2f);
        character.SafeMargin = 0.001f;
        character.Walk = new Vector3(0, 0, -5);
        _h.RunSeconds(1f);
        var settled = character.Position.Y;
        _h.RunSeconds(2f);

        Assert.True(character.IsOnFloor(), $"settled {settled}, at {character.Position}, velocity {character.Velocity}");
        Assert.InRange(settled, 1f, 1.002f);
        Assert.Equal(settled, character.Position.Y, 0.0002f);
    }

    [Fact]
    public void CharacterJumpingOffTheFloorIsNotOnTheFloorAfterTheJumpStep()
    {
        // Godot sets the floor state from the motion's collisions only: a body moving away from the floor it starts on
        // is airborne after the step (ADR 0128).
        _h.AddFloor();
        var character = AddCharacter(new Vector3(0, 0.95f, 0));
        character.SafeMargin = 0.001f;
        _h.RunSeconds(0.5f);
        Assert.True(character.IsOnFloor());

        character.Gravity = 0;
        character.Velocity = new Vector3(0, 4.5f, 0);
        _h.Run(1);

        Assert.False(character.IsOnFloor());
        Assert.Equal(4.5f, character.Velocity.Y, 0.001f);
    }

    [Fact]
    public void CharacterLandsAndStaysOnTheFloor()
    {
        _h.AddFloor();
        var character = AddCharacter(new Vector3(0, 3, 0));
        _h.RunSeconds(1.5f);

        Assert.True(character.IsOnFloor());
        Assert.False(character.IsOnWall());
        Assert.True(Vector3.Distance(Vector3.UnitY, character.GetFloorNormal()) < 1e-5f, $"floor normal {character.GetFloorNormal()}"); // EPA's, float-exact
        Assert.InRange(character.Position.Y, 0.905f, 0.93f); // half height + safe margin (1 cm)
        Assert.InRange(character.Velocity.Y, -0.2f, 0f);   // gravity of one step, removed again by the floor
        Assert.True(character.GetSlideCollisionCount() >= 1);
    }

    [Fact]
    public void CharacterStopsAtWallsAndSlidesAlongThem()
    {
        _h.AddFloor();
        _h.AddStaticBox(new Vector3(3, 1, 0), new Vector3(1, 2, 10)); // wall face at x = 2.5
        var character = AddCharacter(new Vector3(0, 0.91f, 0));
        character.Walk = new Vector3(4, 0, 1);
        _h.RunSeconds(1.5f);

        Assert.True(character.IsOnWall());
        Assert.True(character.IsOnFloor());
        Assert.Equal(-1, character.GetWallNormal().X, 3);
        Assert.InRange(character.Position.X, 2.5f - 0.4f - 0.03f, 2.5f - 0.4f - 0.005f);
        Assert.True(character.Position.Z > 1.2f, $"slid along the wall to z = {character.Position.Z}");
        Assert.Equal(0, character.Velocity.X, 3);
    }

    [Fact]
    public void CharacterWalksUpWalkableSlopesAndDoesNotSlideDownWhenStanding()
    {
        _h.AddFloor();
        // A 30° ramp rising along +X from (2, 0): its top face runs from x = 2 to x ≈ 10.7.
        _h.AddStaticBox(new Vector3(6.58f, 2.067f, 0), new Vector3(10, 1, 6), new Vector3(0, 0, 30), "Ramp");
        var character = AddCharacter(new Vector3(0, 0.91f, 0));
        character.Walk = new Vector3(3, 0, 0);
        _h.RunSeconds(2f);

        Assert.True(character.IsOnFloor());
        Assert.True(character.Position.Y > 2f, $"climbed to {character.Position}");
        Assert.Equal(30, float.RadiansToDegrees(MathF.Acos(character.GetFloorNormal().Y)), 0.5);

        character.Walk = Vector3.Zero;
        _h.RunSeconds(0.25f);
        var standing = character.Position;
        _h.RunSeconds(1f);
        Assert.True(character.IsOnFloor());
        Assert.True(Vector3.Distance(standing, character.Position) < 0.02f, $"slid from {standing} to {character.Position}");
    }

    [Fact]
    public void SteepSlopesAreWallsAndTheCharacterSlidesDown()
    {
        _h.AddFloor();
        _h.AddStaticBox(new Vector3(2, 1, 0), new Vector3(1, 6, 6), new Vector3(0, 0, 30), "Steep"); // 60° face
        var character = AddCharacter(new Vector3(0.5f, 3, 0));
        character.FloorMaxAngleDegrees = 45;
        var sawWall = false;
        for (var i = 0; i < 120; i++)
        {
            _h.Run(1);
            sawWall |= character.IsOnWall() && !character.IsOnFloor();
        }

        Assert.True(sawWall);
        Assert.True(character.IsOnFloor());
        Assert.InRange(character.Position.Y, 0.905f, 0.93f); // ended up on the ground
    }

    [Fact]
    public void CeilingStopsUpwardMotion()
    {
        _h.AddFloor();
        _h.AddStaticBox(new Vector3(0, 3.5f, 0), new Vector3(10, 1, 10), name: "Ceiling"); // underside at y = 3
        var character = AddCharacter(new Vector3(0, 0.91f, 0));
        character.Gravity = 0;
        character.Velocity = new Vector3(0, 6, 0);
        var sawCeiling = false;
        for (var i = 0; i < 40 && !sawCeiling; i++)
        {
            _h.Run(1);
            sawCeiling = character.IsOnCeiling();
        }

        Assert.True(sawCeiling);
        Assert.Equal(0, character.Velocity.Y, 3);
        Assert.InRange(character.Position.Y, 3 - 0.9f - 0.03f, 3 - 0.9f - 0.005f);
    }

    [Fact]
    public void FloorSnapKeepsTheCharacterOnTheFloorStepDown()
    {
        // Two floor levels with a 5 cm step down at x = 1.
        _h.AddStaticBox(new Vector3(-5, -0.5f, 0), new Vector3(12, 1, 6), name: "Upper");
        _h.AddStaticBox(new Vector3(7, -0.55f, 0), new Vector3(12, 1, 6), name: "Lower");
        var snapping = AddCharacter(new Vector3(0, 0.91f, -1.5f));
        var free = AddCharacter(new Vector3(0, 0.91f, 1.5f));
        free.FloorSnapLength = 0;
        snapping.Walk = free.Walk = new Vector3(4, 0, 0);
        _h.RunSeconds(0.25f);

        var snappingLeftFloor = false;
        var freeLeftFloor = false;
        for (var i = 0; i < 30; i++)
        {
            _h.Run(1);
            snappingLeftFloor |= !snapping.IsOnFloor();
            freeLeftFloor |= !free.IsOnFloor();
        }

        Assert.True(snapping.Position.X > 2);
        Assert.False(snappingLeftFloor);
        Assert.True(freeLeftFloor);
        Assert.InRange(snapping.Position.Y, 0.855f, 0.88f);
    }

    // A flight of `count` risers of `rise` m and treads of `tread` m going up along +X from x = 1, a landing, and the same
    // flight down; returns the landing's height.
    private float AddStairs(int count, float rise = 0.17f, float tread = 0.28f, float landing = 2f)
    {
        _h.AddFloor(size: 60f);
        for (var i = 1; i <= count; i++)
        {
            var height = i * rise;
            var up = 1f + (i - 1) * tread;
            var down = 1f + count * tread + landing + (count - i) * tread;
            var length = down + tread - up;
            _h.AddStaticBox(new Vector3(up + length / 2f, height / 2f, 0), new Vector3(length, height, 3), name: $"Stair{i}");
        }

        return count * rise;
    }

    [Fact]
    public void WithMaxStepHeightTheCharacterClimbsAndDescendsStairs()
    {
        var top = AddStairs(6);
        var character = AddCharacter(new Vector3(0, 0.91f, 0), radius: 0.3f);
        character.MaxStepHeight = 0.35f;
        character.Walk = new Vector3(1.4f, 0, 0);

        var highest = 0f;
        var lastY = character.Position.Y;
        var biggestDrop = 0f;
        var framesOffFloor = 0;
        for (var i = 0; i < 600 && character.Position.X < 8.5f; i++)
        {
            _h.Run(1);
            highest = MathF.Max(highest, character.Position.Y);
            biggestDrop = MathF.Max(biggestDrop, lastY - character.Position.Y);
            lastY = character.Position.Y;
            if (!character.IsOnFloor())
                framesOffFloor++;
        }

        Assert.True(character.Position.X > 8.5f, $"stuck at x = {character.Position.X}");
        Assert.InRange(highest, 0.9f + top - 0.02f, 0.9f + top + 0.03f);
        Assert.InRange(character.Position.Y, 0.89f, 0.93f); // back down on the floor
        Assert.True(biggestDrop <= 0.18f, $"dropped {biggestDrop} m in one step");
        Assert.True(framesOffFloor <= 2, $"{framesOffFloor} frames off the floor");
    }

    [Fact]
    public void AStepHigherThanMaxStepHeightIsAWall()
    {
        _h.AddFloor(size: 60f);
        _h.AddStaticBox(new Vector3(3, 0.15f, 0), new Vector3(2, 0.3f, 3), name: "Kerb");
        _h.AddStaticBox(new Vector3(3, 0.25f, 4), new Vector3(2, 0.5f, 3), name: "Block");
        var kerb = AddCharacter(new Vector3(0, 0.91f, 0), radius: 0.3f);
        var block = AddCharacter(new Vector3(0, 0.91f, 4), radius: 0.3f);
        var off = AddCharacter(new Vector3(0, 0.91f, -4), radius: 0.3f);
        _h.AddStaticBox(new Vector3(3, 0.15f, -4), new Vector3(2, 0.3f, 3), name: "Kerb2");
        kerb.MaxStepHeight = block.MaxStepHeight = 0.35f;
        kerb.Walk = block.Walk = off.Walk = new Vector3(1.4f, 0, 0);
        _h.RunSeconds(2f);

        Assert.InRange(kerb.Position.Y, 1.19f, 1.23f);
        Assert.True(kerb.Position.X > 2.5f);
        Assert.True(block.Position.X < 2f && block.Position.Y < 0.95f, $"the 50 cm block was climbed: {block.Position}");
        Assert.True(off.Position.X < 2f, "MaxStepHeight 0 stepped");
    }

    [Fact]
    public void SteppingLeavesASteepSlopeAsItWas()
    {
        // A 60° slope rising along +X from x = 2: perching on it would walk the body up. Stepping changes nothing there.
        _h.AddFloor(size: 60f);
        _h.AddStaticBox(new Vector3(4f, 0f, 0), new Vector3(8, 0.2f, 12), new Vector3(0, 0, 60), name: "Slope");
        var stepping = AddCharacter(new Vector3(0, 0.91f, -2f), radius: 0.3f);
        var plain = AddCharacter(new Vector3(0, 0.91f, 2f), radius: 0.3f);
        stepping.MaxStepHeight = 0.35f;
        stepping.Walk = plain.Walk = new Vector3(1.4f, 0, 0);
        _h.RunSeconds(3f);

        Assert.Equal(plain.Position.Y, stepping.Position.Y, 0.02f);
        Assert.Equal(plain.IsOnFloor(), stepping.IsOnFloor());
    }

    [Fact]
    public void CharacterIsPushedOutOfPenetration()
    {
        _h.AddFloor();
        var character = AddCharacter(new Vector3(0, 0.5f, 0)); // 0.4 m into the floor
        character.Gravity = 0;
        _h.Run(2);
        Assert.InRange(character.Position.Y, 0.905f, 0.95f);
        Assert.True(character.IsOnFloor());
    }

    [Fact]
    public void CharacterPushesDynamicBodies()
    {
        _h.AddFloor();
        var crate = _h.AddBox(new Vector3(2, 0.5f, 0), name: "Crate");
        crate.Mass = 0.2f;
        crate.CollisionLayer = CollisionLayers.Layer(2); // not in the character's mask: it doesn't stop at the crate,
        var character = AddCharacter(new Vector3(0, 0.92f, 0)); // but its kinematic body (layer 1) hits the crate (mask 1)
        character.Walk = new Vector3(3, 0, 0);
        _h.RunSeconds(1.5f);
        Assert.True(crate.Position.X > 2.3f, $"crate at {crate.Position}");
    }

    // ---- interpolation ------------------------------------------------------------------------------------------

    [Fact]
    public void RenderingInterpolatesBetweenTheLastTwoStepsAndPhysicsProcessSeesThePhysicsPose()
    {
        var box = _h.AddBox(new Vector3(0, 100, 0));
        var probe = _h.Add(new PhysicsPoseProbe(box));
        _h.Run(5);
        Assert.Equal(5, probe.Seen.Count);

        // Half-step frames: every other frame runs a step, and frames in between show the midpoint.
        var space = _h.Space;
        _h.Run(1, PhysicsHarness3D.Step * 1.5f); // one step, accumulator left at half a step
        Assert.Equal(0.5f, _h.Tree.PhysicsInterpolationFraction, 3);
        var stepsBefore = space.StepCount;
        var rendered = box.Position.Y;
        _h.Run(1, PhysicsHarness3D.Step * 0.25f); // no step: fraction 0.75
        Assert.Equal(stepsBefore, space.StepCount);
        var later = box.Position.Y;
        Assert.True(later < rendered, "the rendered pose advances between steps");

        // The physics pose (seen by OnPhysicsProcess) is the step result, ahead of the render pose.
        _h.Run(1, PhysicsHarness3D.Step * 0.25f); // fraction 1.0 → a step runs, then fraction 0
        var physicsPose = probe.Seen[^1].Y;
        Assert.True(physicsPose < rendered);
    }

    [Fact]
    public void InterpolatedPoseIsTheExactLerpOfTheLastTwoSteps()
    {
        var box = _h.AddBox(new Vector3(0, 100, 0));
        var other = _h.AddBox(new Vector3(5, 100, 0), name: "Raw");
        other.PhysicsInterpolation = false;
        _h.Run(10);

        // Physics positions after two consecutive steps (other runs uninterpolated, same motion).
        _h.Run(1);
        var y0 = other.Position.Y;
        _h.Run(1);
        var y1 = other.Position.Y;
        Assert.Equal(y0, box.Position.Y, 4); // fraction 0: render = previous step

        _h.Run(1, PhysicsHarness3D.Step * 1.25f); // one more step (y2), fraction 0.25 → lerp(y1, y2, 0.25)
        var y2 = other.Position.Y;
        Assert.Equal(y1 + (y2 - y1) * 0.25f, box.Position.Y, 4);
    }

    [Fact]
    public void TeleportResetsInterpolation()
    {
        var box = _h.AddBox(new Vector3(0, 100, 0));
        _h.Run(10);
        box.Teleport(Transform3D.FromTrs(new Vector3(50, 0, 0), Quaternion.Identity, Vector3.One));
        Assert.Equal(new Vector3(50, 0, 0), box.Position);
        _h.Run(1, PhysicsHarness3D.Step * 1.5f);
        Assert.True(Vector3.Distance(box.Position, new Vector3(50, 0, 0)) < 0.05f, $"no smoothing across the jump: {box.Position}");
    }

    [Fact]
    public void PausedTreesFreezePhysics()
    {
        var box = _h.AddBox(new Vector3(0, 100, 0));
        _h.Run(5);
        _h.Tree.Paused = true;
        var y = box.Position.Y;
        var steps = _h.Space.StepCount;
        _h.Run(10, PhysicsHarness3D.Step * 1.37f);
        Assert.Equal(y, box.Position.Y);
        Assert.Equal(steps, _h.Space.StepCount);
    }
}
